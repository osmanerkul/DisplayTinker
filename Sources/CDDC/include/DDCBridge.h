#ifndef DDCBridge_h
#define DDCBridge_h

#include <CoreFoundation/CoreFoundation.h>
#include <CoreGraphics/CoreGraphics.h>
#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct DDCVCPValue {
    uint16_t current;
    uint16_t maximum;
    bool success;
} DDCVCPValue;

/// Returns true if IOAVService symbols are available (Apple Silicon).
bool DDCIsIOAVServiceAvailable(void);

/// Reads a VCP feature (e.g. 0x10 for brightness) directly from an external monitor via DDC/CI.
DDCVCPValue DDCReadVCP(CGDirectDisplayID displayID, uint8_t vcpCode);

/// Writes a VCP feature (e.g. 0x10 for brightness) directly to an external monitor via DDC/CI.
bool DDCWriteVCP(CGDirectDisplayID displayID, uint8_t vcpCode, uint16_t value);

/// Reads brightness [0.0, 1.0] via Apple DisplayServices (built-in / Apple Studio Display / XDR).
bool DisplayServicesReadBrightness(CGDirectDisplayID displayID, float *outBrightness);

/// Writes brightness [0.0, 1.0] via Apple DisplayServices (built-in / Apple Studio Display / XDR).
bool DisplayServicesWriteBrightness(CGDirectDisplayID displayID, float brightness);

#ifdef __cplusplus
}
#endif

#endif /* DDCBridge_h */
