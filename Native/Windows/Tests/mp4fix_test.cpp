// Runs SSCRMp4Fix on a Mac or on Linux, on a file that was recorded on Windows.
//   c++ -std=c++17 -fsanitize=address,undefined Native/Windows/Tests/mp4fix_test.cpp -o /tmp/mp4fix
//   /tmp/mp4fix IN.mp4 SECOND_PICTURE_SECONDS OUT.mp4
// Then changes random bytes of the index many times, which must not crash.
#include "../SSCRMp4Fix.h"

#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <iterator>
#include <random>

int main(int count, char **arguments) {
    if (count != 4) return puts("usage: mp4fix IN SECOND_PICTURE_SECONDS OUT"), 2;
    std::ifstream in(arguments[1], std::ios::binary);
    std::vector<uint8_t> file((std::istreambuf_iterator<char>(in)), {});
    auto number = [&file](size_t at) { return (size_t)file[at] << 24 | (size_t)file[at + 1] << 16 | (size_t)file[at + 2] << 8 | file[at + 3]; };
    size_t at = 0;
    while (at + 8 <= file.size() && memcmp(&file[at + 4], "moov", 4)) {
        if (number(at) < 8) return puts("cannot read the file"), 1;
        at += number(at);
    }
    if (at + 8 > file.size() || at + number(at) != file.size()) return puts("moov is not the last box"), 1;
    const std::vector<uint8_t> moov(file.begin() + (ptrdiff_t)at, file.end());
    const int64_t secondNs = (int64_t)(atof(arguments[2]) * 1e9);

    SSCRMp4Fix fix(moov);
    const bool changed = fix.Apply(0, secondNs, true);
    printf("changed %d, moved by %.1f ms, label %d, %zu -> %zu bytes\n", changed, (double)-fix.ShiftNs() / 1e6, fix.Labelled(),
           moov.size(), fix.Data().size());
    SSCRMp4Fix again(fix.Data());
    if (again.Apply(0, secondNs, true)) return puts("FAIL a corrected file is changed again"), 1;

    std::ofstream out(arguments[3], std::ios::binary);
    out.write((const char *)file.data(), (std::streamsize)at);
    out.write((const char *)fix.Data().data(), (std::streamsize)fix.Data().size());

    std::mt19937 random(1);
    for (int i = 0; i < 20000; i++) {
        std::vector<uint8_t> damaged = moov;
        // Mostly in the first part, where the box headers are.
        for (int n = 0; n < 4; n++) damaged[random() % (n ? 700 : damaged.size())] = (uint8_t)random();
        if (i % 4 == 0) damaged.resize(random() % damaged.size());
        SSCRMp4Fix(damaged).Apply(0, secondNs, true);
    }
    puts("PASS damaged files");
}
