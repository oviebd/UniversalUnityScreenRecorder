#include "SSCRJava.h"

#include <jni.h>
#include <string.h>

namespace {

JavaVM *g_vm = nullptr;
jclass g_class = nullptr;

/// The caller is a thread that Java knows, as Unity's main thread is.
JNIEnv *Env() {
    JNIEnv *env = nullptr;
    if (!g_vm || g_vm->GetEnv(reinterpret_cast<void **>(&env), JNI_VERSION_1_6) != JNI_OK) return nullptr;
    return g_class ? env : nullptr;
}

/// Writes a Java exception to the log. True when there was one.
bool Failed(JNIEnv *env) {
    if (!env->ExceptionCheck()) return false;
    env->ExceptionDescribe();
    env->ExceptionClear();
    return true;
}

jbyteArray ToBytes(JNIEnv *env, const char *text) {
    jsize length = (jsize)strlen(text);
    jbyteArray bytes = env->NewByteArray(length);
    if (bytes) env->SetByteArrayRegion(bytes, 0, length, reinterpret_cast<const jbyte *>(text));
    return bytes;
}

std::string ToString(JNIEnv *env, jbyteArray bytes) {
    if (!bytes) return "";
    std::string text((size_t)env->GetArrayLength(bytes), '\0');
    env->GetByteArrayRegion(bytes, 0, (jsize)text.size(), reinterpret_cast<jbyte *>(&text[0]));
    return text;
}

}  // namespace

/// Called by System.loadLibrary in SSCRAndroid.java, where its class can be found.
extern "C" JNIEXPORT jint JNI_OnLoad(JavaVM *vm, void *) {
    JNIEnv *env = nullptr;
    if (vm->GetEnv(reinterpret_cast<void **>(&env), JNI_VERSION_1_6) != JNI_OK) return JNI_ERR;
    jclass found = env->FindClass("com/sunshine/camerarecorder/SSCRAndroid");
    if (Failed(env) || !found) return JNI_VERSION_1_6;
    g_class = (jclass)env->NewGlobalRef(found);
    g_vm = vm;
    env->DeleteLocalRef(found);
    return JNI_VERSION_1_6;
}

extern "C" JNIEXPORT void JNICALL
Java_com_sunshine_camerarecorder_SSCRAndroid_saveFinished(JNIEnv *env, jclass, jint save, jint error, jbyteArray text) {
    SSCRJavaSaves().Finish(save, (SSCRErrorCode)error, ToString(env, text));
}

bool SSCRJavaIsReady() { return Env() != nullptr; }

SSCRPermission SSCRJavaMicrophonePermission() {
    JNIEnv *env = Env();
    if (!env) return SSCRPermissionDenied;
    jmethodID method = env->GetStaticMethodID(g_class, "microphonePermission", "()I");
    jint permission = method ? env->CallStaticIntMethod(g_class, method) : 0;
    return Failed(env) ? SSCRPermissionDenied : (SSCRPermission)permission;
}

void SSCRJavaRequestMicrophonePermission() {
    JNIEnv *env = Env();
    if (!env) return;
    jmethodID method = env->GetStaticMethodID(g_class, "requestMicrophonePermission", "()V");
    if (method) env->CallStaticVoidMethod(g_class, method);
    Failed(env);
}

const std::string &SSCRJavaHevcEncoder() {
    static std::string name;
    static bool asked = false;
    JNIEnv *env = asked ? nullptr : Env();
    if (!env) return name;
    asked = true;
    jmethodID method = env->GetStaticMethodID(g_class, "hevcEncoder", "()[B");
    auto bytes = method ? (jbyteArray)env->CallStaticObjectMethod(g_class, method) : nullptr;
    if (Failed(env) || !bytes) return name;
    name = ToString(env, bytes);
    env->DeleteLocalRef(bytes);
    return name;
}

SSCRSaves &SSCRJavaSaves() {
    static SSCRSaves saves;
    return saves;
}

void SSCRJavaSave(int save, const char *path, const char *folder) {
    JNIEnv *env = Env();
    if (!env) {
        SSCRJavaSaves().Finish(save, SSCRErrorSaveToGalleryFailed, "The plugin's Java class was not loaded.");
        return;
    }
    jmethodID method = env->GetStaticMethodID(g_class, "save", "(I[B[B)V");
    jbyteArray pathBytes = method ? ToBytes(env, path) : nullptr;
    jbyteArray folderBytes = pathBytes ? ToBytes(env, folder) : nullptr;
    if (folderBytes) env->CallStaticVoidMethod(g_class, method, save, pathBytes, folderBytes);
    if (Failed(env)) SSCRJavaSaves().Finish(save, SSCRErrorSaveToGalleryFailed, "The copy could not be started. The log has the reason.");
    env->DeleteLocalRef(pathBytes);
    env->DeleteLocalRef(folderBytes);
}
