// Corrects two things in files from Windows' MP4 writer. Plain C++, so that it can be tested anywhere.
#pragma once

#include <cstdint>
#include <cstring>
#include <vector>

/// Works on the contents of the file's `moov` box.
///
/// 1. The file does not say how its colors were converted. Adds a `colr` box for BT.709.
/// 2. With B-frames, the writer shows every picture one frame too late. Moves them back.
class SSCRMp4Fix {
public:
    explicit SSCRMp4Fix(std::vector<uint8_t> moov) : _data(std::move(moov)) {}

    /// `firstNs` is the time that the first picture should have. False when nothing was changed.
    bool Apply(int64_t firstNs, bool addLabel) {
        Box moov, trak;
        if (!Read(0, _data.size(), &moov) || !Is(moov, "moov")) return false;
        for (size_t at = moov.at + 8; Read(at, moov.at + moov.size, &trak); at += trak.size) {
            if (Is(trak, "trak") && IsVideo(trak)) return Fix(moov, trak, firstNs, addLabel);
        }
        return false;
    }

    const std::vector<uint8_t> &Data() const { return _data; }
    int64_t ShiftNs() const { return _shiftNs; }
    bool Labelled() const { return _labelled; }

private:
    struct Box {
        size_t at = 0;
        size_t size = 0;
    };

    uint32_t Get(size_t at) const {
        return (uint32_t)_data[at] << 24 | (uint32_t)_data[at + 1] << 16 | (uint32_t)_data[at + 2] << 8 | _data[at + 3];
    }
    void Set(size_t at, uint32_t value) {
        for (int i = 0; i < 4; i++) _data[at + i] = (uint8_t)(value >> (24 - 8 * i));
    }
    bool Is(const Box &box, const char *type) const { return memcmp(&_data[box.at + 4], type, 4) == 0; }

    /// Reads the box at `at`, which must end before `end`. 64-bit sizes do not occur inside `moov`.
    bool Read(size_t at, size_t end, Box *box) const {
        if (end > _data.size() || at + 8 > end) return false;
        *box = {at, Get(at)};
        return box->size >= 8 && box->size <= end - at;
    }

    bool Find(const Box &parent, const char *type, Box *box) const {
        for (size_t at = parent.at + 8; Read(at, parent.at + parent.size, box); at += box->size)
            if (Is(*box, type)) return true;
        return false;
    }

    bool IsVideo(const Box &trak) const {
        Box mdia, hdlr;
        return Find(trak, "mdia", &mdia) && Find(mdia, "hdlr", &hdlr) && hdlr.size >= 20 && memcmp(&_data[hdlr.at + 16], "vide", 4) == 0;
    }

    bool Fix(const Box &moov, const Box &trak, int64_t firstNs, bool addLabel) {
        Box mdia, mdhd, minf, stbl, stsd, entry;
        if (!Find(trak, "mdia", &mdia) || !Find(mdia, "mdhd", &mdhd) || !Find(mdia, "minf", &minf) || !Find(minf, "stbl", &stbl))
            return false;
        const bool isLong = _data[mdhd.at + 8] == 1;
        if (mdhd.size >= (isLong ? 44u : 32u)) MoveBack(stbl, Get(mdhd.at + (isLong ? 28 : 20)), firstNs);

        // 16 bytes before the only entry. The entry's own boxes start after 86 bytes.
        if (addLabel && Find(stbl, "stsd", &stsd) && stsd.size > 16 && Read(stsd.at + 16, stsd.at + stsd.size, &entry) && entry.size >= 86) {
            Box box;
            bool exists = false;
            for (size_t at = entry.at + 86; Read(at, entry.at + entry.size, &box); at += box.size) exists |= Is(box, "colr");
            if (!exists) {
                // Primaries, transfer function and matrix are 1 (BT.709), and the range is limited.
                static const uint8_t label[] = {0, 0, 0, 19, 'c', 'o', 'l', 'r', 'n', 'c', 'l', 'x', 0, 1, 0, 1, 0, 1, 0};
                for (const Box &outer : {moov, trak, mdia, minf, stbl, stsd, entry}) Set(outer.at, Get(outer.at) + sizeof(label));
                _data.insert(_data.begin() + (ptrdiff_t)(entry.at + entry.size), label, label + sizeof(label));
                _labelled = true;
            }
        }
        return _labelled || _shiftNs != 0;
    }

    /// Picture time = decoding time (sum of `stts`) + offset (`ctts`). Taking the shift out of the first
    /// picture's offset and out of the distance to the second moves all pictures.
    void MoveBack(const Box &stbl, uint32_t timescale, int64_t firstNs) {
        Box stts, ctts;
        if (!timescale || !Find(stbl, "stts", &stts) || !Find(stbl, "ctts", &ctts) || stts.size < 24 || ctts.size < 24) return;
        if (Get(stts.at + 16) != 1 || Get(ctts.at + 16) != 1) return;
        const int64_t distance = Get(stts.at + 20), offset = Get(ctts.at + 20);
        const int64_t shift = offset - (firstNs * timescale + 500000000) / 1000000000;
        // Rounding is not a shift, and more than a quarter of a second would be something else.
        if (shift * 1000 < timescale * 2 || shift * 4 > timescale || shift > distance || shift > offset) return;
        Set(stts.at + 20, (uint32_t)(distance - shift));
        Set(ctts.at + 20, (uint32_t)(offset - shift));
        _shiftNs = shift * 1000000000 / timescale;
    }

    std::vector<uint8_t> _data;
    int64_t _shiftNs = 0;
    bool _labelled = false;
};
