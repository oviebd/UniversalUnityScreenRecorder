// Copies finished videos to the user's Videos folder.
#pragma once

#include <string>

/// Copies in the background. Watch SSCRGallerySaves for the result.
class SSCRSaves;
SSCRSaves &SSCRGallerySaves();
int SSCRSaveToVideos(const std::string &path, const std::string &folder);
