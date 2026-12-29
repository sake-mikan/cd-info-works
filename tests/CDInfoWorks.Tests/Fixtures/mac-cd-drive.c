// A stand-in for a macOS CD drive: MacCdTests loads it in place of libc. It checks requests with Apple's own header.
#include <errno.h>
#include <stdarg.h>
#include <stdint.h>
#include <string.h>
#include <IOKit/storage/IOCDMediaBSDClient.h>

enum { LEAD_OUT = 1500, TRACK_2 = 600, INDEX_1 = 640 }; // sectors; track 2 has a pregap of 40
enum { C2_SIZE = 294, SUBCHANNEL_SIZE = 96 }; // only in the table of IOCDTypes.h, without names
static uint8_t bcd(int n) { return (uint8_t)(n / 10 * 16 + n % 10); }

int open(const char *path, int flags, ...) {
    if (strcmp(path, "/dev/rdisk77") || flags != 4) { errno = EACCES; return -1; }
    return 77;
}
int close(int fd) { return fd == 77 ? 0 : -1; }

static void subchannel(uint8_t *out, int lba) {
    uint8_t q[12] = {0x01, bcd(lba < TRACK_2 ? 1 : 2), bcd(lba >= TRACK_2 && lba < INDEX_1 ? 0 : 1)};
    int t = lba + 150;
    q[7] = bcd(t / 4500); q[8] = bcd(t / 75 % 60); q[9] = bcd(t % 75);
    uint16_t crc = 0;
    for (int i = 0; i < 10; i++) {
        crc ^= (uint16_t)(q[i] << 8);
        for (int b = 0; b < 8; b++) crc = (uint16_t)((crc << 1) ^ (crc & 0x8000 ? 0x1021 : 0));
    }
    crc = (uint16_t)~crc; q[10] = (uint8_t)(crc >> 8); q[11] = (uint8_t)crc;
    for (int i = 0; i < 96; i++) out[i] = (uint8_t)((q[i / 8] >> (7 - i % 8) & 1) << 6);
}

int ioctl(int fd, unsigned long request, ...) {
    va_list list;
    va_start(list, request);
    dk_cd_read_t *r = va_arg(list, dk_cd_read_t *);
    va_end(list);
    if (fd != 77) { errno = EBADF; return -1; }
    if (request != DKIOCCDREAD) { errno = ENOTTY; return -1; }
    uint32_t size = 0;
    if (r->sectorArea & kCDSectorAreaUser) size += kCDSectorSizeCDDA;
    if (r->sectorArea & kCDSectorAreaErrorFlags) size += C2_SIZE;
    if (r->sectorArea & kCDSectorAreaSubChannel) size += SUBCHANNEL_SIZE;
    if (r->sectorType != kCDSectorTypeCDDA || !size || r->offset % size || r->bufferLength % size) { errno = EINVAL; return -1; }
    uint32_t count = r->bufferLength / size;
    uint64_t lba = r->offset / size;
    if (lba >= LEAD_OUT) { errno = EIO; return -1; }
    if (count > LEAD_OUT - lba) count = (uint32_t)(LEAD_OUT - lba);
    uint8_t *out = r->buffer;
    for (uint32_t s = 0; s < count; s++, lba++) {
        for (uint32_t i = 0; i < 588; i++) { // the same formula as MacCdTests.Sample
            uint32_t v = (uint32_t)(lba * 588 + i) * 2654435761u;
            memcpy(out, &v, 4); out += 4;
        }
        if (r->sectorArea & kCDSectorAreaErrorFlags) {
            memset(out, 0, C2_SIZE);
            if (lba == 100) out[293] = 1;
            out += C2_SIZE;
        }
        if (r->sectorArea & kCDSectorAreaSubChannel) { subchannel(out, (int)lba); out += SUBCHANNEL_SIZE; }
    }
    r->bufferLength = count * size;
    return 0;
}
