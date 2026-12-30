// Calls SSCRAndroid.java, for what Android offers only to Java.
#pragma once

#include <string>

#include "SSCRApi.h"
#include "SSCRSaves.h"

/// False until C# has loaded the Java class. The functions below then do nothing.
bool SSCRJavaIsReady();

SSCRPermission SSCRJavaMicrophonePermission();
void SSCRJavaRequestMicrophonePermission();

/// The name of the hardware encoder for HEVC. Empty when there is none. Asks Java once.
const std::string &SSCRJavaHevcEncoder();

/// Copies in the background. The result goes to SSCRJavaSaves.
void SSCRJavaSave(int save, const char *path, const char *folder);
SSCRSaves &SSCRJavaSaves();
