package com.sunshine.camerarecorder;

import android.Manifest;
import android.app.Activity;
import android.app.Fragment;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaScannerConnection;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.provider.MediaStore;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;

/**
 * What Android offers only to Java: permissions, the list of encoders and the gallery. Called by
 * SSCRJava.cpp. Texts travel as UTF-8 bytes, because JNI strings cannot hold every character.
 */
@SuppressWarnings("deprecation")  // the replacements need libraries that a game may not have
public final class SSCRAndroid {
    static {
        System.loadLibrary("SSCameraRecorder");
    }

    // Same values as SSCRPermission in SSCRApi.h.
    private static final int NOT_ASKED = 0, GRANTED = 1, DENIED = 2, NOT_DECLARED = 3;
    // Same values as SSCRErrorCode in SSCRApi.h.
    private static final int NO_ERROR = 0, GALLERY_PERMISSION_DENIED = 15, SAVE_TO_GALLERY_FAILED = 16;

    private static volatile boolean s_microphoneAnswered;

    private SSCRAndroid() {}

    private static native void saveFinished(int save, int error, byte[] text);

    private static Activity activity() {
        try {
            return (Activity) Class.forName("com.unity3d.player.UnityPlayer").getField("currentActivity").get(null);
        } catch (ReflectiveOperationException e) {
            throw new IllegalStateException("Unity's activity was not found.", e);
        }
    }

    // ---------------------------------------------------------------- Permissions

    static int microphonePermission() {
        int permission = permission(activity(), Manifest.permission.RECORD_AUDIO);
        return permission == NOT_ASKED && s_microphoneAnswered ? DENIED : permission;
    }

    static void requestMicrophonePermission() {
        request(Manifest.permission.RECORD_AUDIO, () -> s_microphoneAnswered = true);
    }

    /** Android does not tell whether the user has said no, so that looks like NOT_ASKED. */
    private static int permission(Context context, String name) {
        if (context.checkSelfPermission(name) == PackageManager.PERMISSION_GRANTED) return GRANTED;
        try {
            PackageInfo info = context.getPackageManager().getPackageInfo(context.getPackageName(), PackageManager.GET_PERMISSIONS);
            if (info.requestedPermissions != null)
                for (String declared : info.requestedPermissions)
                    if (declared.equals(name)) return NOT_ASKED;
        } catch (PackageManager.NameNotFoundException e) {
            return NOT_DECLARED;
        }
        return NOT_DECLARED;
    }

    /** Asks the user. If they said no for good, Android answers by itself. */
    private static void request(String name, Runnable onAnswer) {
        Activity activity = activity();
        activity.runOnUiThread(() -> {
            PermissionRequest request = new PermissionRequest();
            request.name = name;
            request.onAnswer = onAnswer;
            activity.getFragmentManager().beginTransaction().add(request, "SSCRPermission").commitAllowingStateLoss();
        });
    }

    /** Has no picture. It exists because only an activity or a fragment hears the answer. */
    public static final class PermissionRequest extends Fragment {
        private String name;
        private Runnable onAnswer;

        @Override public void onCreate(Bundle state) {
            super.onCreate(state);
            if (name != null) requestPermissions(new String[] {name}, 1);
            else finish();  // Android made this one again after it had ended the app
        }

        @Override public void onRequestPermissionsResult(int code, String[] names, int[] results) {
            finish();
        }

        @Override public void onDestroy() {
            super.onDestroy();
            answer();
        }

        private void finish() {
            answer();
            getFragmentManager().beginTransaction().remove(this).commitAllowingStateLoss();
        }

        private void answer() {
            Runnable answer = onAnswer;
            onAnswer = null;
            if (answer != null) answer.run();
        }
    }

    // ---------------------------------------------------------------- Encoders

    /** The name of a hardware encoder for HEVC, or null. Software is too slow to record a game. */
    static byte[] hevcEncoder() {
        for (MediaCodecInfo codec : new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos()) {
            if (!codec.isEncoder() || !isHardware(codec)) continue;
            for (String type : codec.getSupportedTypes()) {
                if (!type.equalsIgnoreCase("video/hevc")) continue;
                if (canRecord(codec.getCapabilitiesForType(type))) return utf8(codec.getName());
            }
        }
        return null;
    }

    /** Leaves out variants for protected video, and those that cannot keep to a bitrate. */
    private static boolean canRecord(MediaCodecInfo.CodecCapabilities can) {
        if (can.isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_SecurePlayback)) return false;
        if (!can.getEncoderCapabilities().isBitrateModeSupported(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR)) return false;
        for (int format : can.colorFormats)
            if (format == MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface) return true;
        return false;
    }

    private static boolean isHardware(MediaCodecInfo codec) {
        if (Build.VERSION.SDK_INT >= 29) return codec.isHardwareAccelerated();
        String name = codec.getName().toLowerCase();
        return !name.startsWith("omx.google.") && !name.startsWith("c2.android.") && !name.contains(".sw.");
    }

    // ---------------------------------------------------------------- Gallery

    /** Copies a video to the shared folder Movies, where the phone's gallery finds it. */
    static void save(int save, byte[] pathUtf8, byte[] folderUtf8) {
        File source = new File(new String(pathUtf8, StandardCharsets.UTF_8));
        String folder = new String(folderUtf8, StandardCharsets.UTF_8);
        Context context = activity().getApplicationContext();
        if (Build.VERSION.SDK_INT >= 29) {
            inBackground(save, () -> saveWithMediaStore(context, source, folder));
            return;
        }
        // Older versions have no way to add a video without this permission.
        String permission = Manifest.permission.WRITE_EXTERNAL_STORAGE;
        if (permission(context, permission) == NOT_ASKED)
            request(permission, () -> saveAsFile(save, context, source, folder));
        else saveAsFile(save, context, source, folder);
    }

    private static void saveAsFile(int save, Context context, File source, String folder) {
        if (permission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) != GRANTED)
            saveFinished(save, GALLERY_PERMISSION_DENIED, utf8("The user did not allow access to the phone's storage."));
        else inBackground(save, () -> saveAsFile(context, source, folder));
    }

    private interface Copy {
        String run() throws IOException;
    }

    private static void inBackground(int save, Copy copy) {
        new Thread(() -> {
            try {
                saveFinished(save, NO_ERROR, utf8(copy.run()));
            } catch (IOException | RuntimeException e) {
                saveFinished(save, SAVE_TO_GALLERY_FAILED, utf8(e.getMessage() != null ? e.getMessage() : e.toString()));
            }
        }, "SSCR Save").start();
    }

    /** Android picks another name itself if the file exists. */
    private static String saveWithMediaStore(Context context, File source, String folder) throws IOException {
        ContentResolver resolver = context.getContentResolver();
        ContentValues values = new ContentValues();
        values.put(MediaStore.MediaColumns.DISPLAY_NAME, source.getName());
        values.put(MediaStore.MediaColumns.MIME_TYPE, "video/mp4");
        values.put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_MOVIES + (folder.isEmpty() ? "" : "/" + folder));
        values.put(MediaStore.MediaColumns.IS_PENDING, 1);
        Uri uri = resolver.insert(MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY), values);
        if (uri == null) throw new IOException("Android did not create a file in the gallery.");
        boolean complete = false;
        try {
            try (InputStream in = new FileInputStream(source); OutputStream out = resolver.openOutputStream(uri)) {
                copy(in, out);
            }
            values.clear();
            values.put(MediaStore.MediaColumns.IS_PENDING, 0);
            resolver.update(uri, values, null, null);
            complete = true;
        } finally {
            if (!complete) resolver.delete(uri, null, null);
        }
        try (Cursor cursor = resolver.query(uri, new String[] {MediaStore.MediaColumns.DATA}, null, null, null)) {
            if (cursor != null && cursor.moveToFirst() && cursor.getString(0) != null) return cursor.getString(0);
        }
        return uri.toString();
    }

    private static String saveAsFile(Context context, File source, String folder) throws IOException {
        File movies = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_MOVIES);
        File target = folder.isEmpty() ? movies : new File(movies, folder);
        if (!target.isDirectory() && !target.mkdirs()) throw new IOException("Cannot create the folder " + target);
        String name = source.getName();
        int dot = name.lastIndexOf('.');
        String stem = dot > 0 ? name.substring(0, dot) : name, extension = dot > 0 ? name.substring(dot) : "";
        File file = new File(target, name);
        for (int i = 1; !file.createNewFile(); i++) file = new File(target, stem + " (" + i + ")" + extension);
        boolean complete = false;
        try {
            try (InputStream in = new FileInputStream(source); OutputStream out = new FileOutputStream(file)) {
                copy(in, out);
            }
            complete = true;
        } finally {
            if (!complete) file.delete();
        }
        MediaScannerConnection.scanFile(context, new String[] {file.getPath()}, new String[] {"video/mp4"}, null);
        return file.getPath();
    }

    private static void copy(InputStream in, OutputStream out) throws IOException {
        if (out == null) throw new IOException("Android did not open the file in the gallery.");
        byte[] buffer = new byte[1 << 16];
        for (int count = in.read(buffer); count >= 0; count = in.read(buffer)) out.write(buffer, 0, count);
    }

    private static byte[] utf8(String text) {
        return text.getBytes(StandardCharsets.UTF_8);
    }
}
