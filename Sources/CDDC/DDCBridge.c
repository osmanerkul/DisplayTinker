#include "DDCBridge.h"
#include <IOKit/IOKitLib.h>
#include <dlfcn.h>
#include <stdio.h>
#include <string.h>
#include <unistd.h>

typedef CFTypeRef IOAVServiceRef;

typedef IOAVServiceRef (*IOAVServiceCreateWithServiceFn)(CFAllocatorRef allocator, io_service_t service);
typedef IOReturn (*IOAVServiceReadI2CFn)(IOAVServiceRef service, uint32_t chipAddress, uint32_t offset, void *outputBuffer, uint32_t outputBufferSize);
typedef IOReturn (*IOAVServiceWriteI2CFn)(IOAVServiceRef service, uint32_t chipAddress, uint32_t offset, void *inputBuffer, uint32_t inputBufferSize);

typedef int (*DisplayServicesGetBrightnessFn)(CGDirectDisplayID display, float *brightness);
typedef int (*DisplayServicesSetBrightnessFn)(CGDirectDisplayID display, float brightness);

static IOAVServiceCreateWithServiceFn gIOAVServiceCreateWithService = NULL;
static IOAVServiceReadI2CFn gIOAVServiceReadI2C = NULL;
static IOAVServiceWriteI2CFn gIOAVServiceWriteI2C = NULL;
static bool gIOAVLoaded = false;

static DisplayServicesGetBrightnessFn gDisplayServicesGetBrightness = NULL;
static DisplayServicesSetBrightnessFn gDisplayServicesSetBrightness = NULL;
static bool gDisplayServicesLoaded = false;

static void LoadIOAVServiceSymbols(void) {
    if (gIOAVLoaded) return;
    gIOAVLoaded = true;

    void *handle = dlopen("/System/Library/Frameworks/IOKit.framework/IOKit", RTLD_LAZY);
    if (!handle) {
        handle = RTLD_DEFAULT;
    }

    gIOAVServiceCreateWithService = (IOAVServiceCreateWithServiceFn)dlsym(handle, "IOAVServiceCreateWithService");
    gIOAVServiceReadI2C = (IOAVServiceReadI2CFn)dlsym(handle, "IOAVServiceReadI2C");
    gIOAVServiceWriteI2C = (IOAVServiceWriteI2CFn)dlsym(handle, "IOAVServiceWriteI2C");
}

static void LoadDisplayServicesSymbols(void) {
    if (gDisplayServicesLoaded) return;
    gDisplayServicesLoaded = true;

    void *handle = dlopen("/System/Library/PrivateFrameworks/DisplayServices.framework/DisplayServices", RTLD_LAZY);
    if (!handle) return;

    gDisplayServicesGetBrightness = (DisplayServicesGetBrightnessFn)dlsym(handle, "DisplayServicesGetBrightness");
    gDisplayServicesSetBrightness = (DisplayServicesSetBrightnessFn)dlsym(handle, "DisplayServicesSetBrightness");
}

bool DDCIsIOAVServiceAvailable(void) {
    LoadIOAVServiceSymbols();
    return gIOAVServiceCreateWithService != NULL &&
           gIOAVServiceReadI2C != NULL &&
           gIOAVServiceWriteI2C != NULL;
}

static bool CFNumberToUInt32(CFTypeRef value, uint32_t *out) {
    if (!value || CFGetTypeID(value) != CFNumberGetTypeID()) return false;
    int64_t tmp = 0;
    if (!CFNumberGetValue((CFNumberRef)value, kCFNumberSInt64Type, &tmp)) return false;
    *out = (uint32_t)tmp;
    return true;
}

static io_service_t FindMatchingDCPAVServiceProxy(io_service_t fbService) {
    io_string_t fbPath;
    if (IORegistryEntryGetPath(fbService, kIOServicePlane, fbPath) != KERN_SUCCESS) {
        return IO_OBJECT_NULL;
    }

    // Extract display controller token from fbPath:
    //   ".../disp0@.../IOMobileFramebufferShim"    -> look for "/dcp@" in proxy path
    //   ".../dispext0@.../IOMobileFramebufferShim" -> look for "/dcpext0@" in proxy path
    char targetToken[64] = {0};
    const char *dispExt = strstr(fbPath, "/dispext");
    if (dispExt) {
        const char *at = strchr(dispExt + 8, '@');
        if (at && (size_t)(at - (dispExt + 8)) < 16) {
            size_t len = (size_t)(at - (dispExt + 8));
            snprintf(targetToken, sizeof(targetToken), "/dcpext%.*s@", (int)len, dispExt + 8);
        }
    } else if (strstr(fbPath, "/disp0@")) {
        snprintf(targetToken, sizeof(targetToken), "/dcp@");
    }

    if (targetToken[0] == '\0') {
        return IO_OBJECT_NULL;
    }

    CFMutableDictionaryRef matching = IOServiceMatching("DCPAVServiceProxy");
    if (!matching) return IO_OBJECT_NULL;

    io_iterator_t iterator = IO_OBJECT_NULL;
    kern_return_t kr = IOServiceGetMatchingServices(kIOMainPortDefault, matching, &iterator);
    if (kr != KERN_SUCCESS || iterator == IO_OBJECT_NULL) {
        return IO_OBJECT_NULL;
    }

    io_service_t found = IO_OBJECT_NULL;
    io_service_t entry = IO_OBJECT_NULL;
    while ((entry = IOIteratorNext(iterator)) != IO_OBJECT_NULL) {
        io_string_t proxyPath;
        if (IORegistryEntryGetPath(entry, kIOServicePlane, proxyPath) == KERN_SUCCESS) {
            if (strstr(proxyPath, targetToken) != NULL) {
                // Ensure it is an external display service if Location is present
                CFTypeRef locRef = IORegistryEntryCreateCFProperty(entry, CFSTR("Location"), kCFAllocatorDefault, 0);
                bool isExternal = true;
                if (locRef && CFGetTypeID(locRef) == CFStringGetTypeID()) {
                    isExternal = (CFStringCompare((CFStringRef)locRef, CFSTR("External"), 0) == kCFCompareEqualTo);
                }
                if (locRef) CFRelease(locRef);

                if (isExternal) {
                    found = entry;
                    break;
                }
            }
        }
        IOObjectRelease(entry);
    }

    IOObjectRelease(iterator);
    return found;
}

static IOAVServiceRef CopyIOAVServiceForDisplay(CGDirectDisplayID displayID) {
    LoadIOAVServiceSymbols();
    if (!DDCIsIOAVServiceAvailable()) return NULL;

    uint32_t targetVendor = CGDisplayVendorNumber(displayID);
    uint32_t targetModel = CGDisplayModelNumber(displayID);
    uint32_t targetSerial = CGDisplaySerialNumber(displayID);

    CFMutableDictionaryRef matching = IOServiceMatching("IOMobileFramebufferShim");
    if (!matching) return NULL;

    io_iterator_t iterator = IO_OBJECT_NULL;
    kern_return_t kr = IOServiceGetMatchingServices(kIOMainPortDefault, matching, &iterator);
    if (kr != KERN_SUCCESS || iterator == IO_OBJECT_NULL) {
        return NULL;
    }

    io_service_t bestService = IO_OBJECT_NULL;
    int bestScore = 0;

    io_service_t fbService = IO_OBJECT_NULL;
    while ((fbService = IOIteratorNext(iterator)) != IO_OBJECT_NULL) {
        CFTypeRef attrsRef = IORegistryEntryCreateCFProperty(
            fbService,
            CFSTR("DisplayAttributes"),
            kCFAllocatorDefault,
            0
        );

        if (attrsRef && CFGetTypeID(attrsRef) == CFDictionaryGetTypeID()) {
            CFDictionaryRef attrs = (CFDictionaryRef)attrsRef;
            CFDictionaryRef productAttrs = (CFDictionaryRef)CFDictionaryGetValue(attrs, CFSTR("ProductAttributes"));
            if (productAttrs && CFGetTypeID(productAttrs) == CFDictionaryGetTypeID()) {
                uint32_t vendor = 0, model = 0, serial = 0;
                bool hasVendor = CFNumberToUInt32(CFDictionaryGetValue(productAttrs, CFSTR("LegacyManufacturerID")), &vendor);
                bool hasModel = CFNumberToUInt32(CFDictionaryGetValue(productAttrs, CFSTR("ProductID")), &model);
                bool hasSerial = CFNumberToUInt32(CFDictionaryGetValue(productAttrs, CFSTR("SerialNumber")), &serial);

                if (hasVendor && hasModel && vendor == targetVendor && model == targetModel) {
                    int score = (hasSerial && serial == targetSerial) ? 2 : 1;
                    if (score > bestScore) {
                        io_service_t proxy = FindMatchingDCPAVServiceProxy(fbService);
                        if (proxy != IO_OBJECT_NULL) {
                            if (bestService != IO_OBJECT_NULL) {
                                IOObjectRelease(bestService);
                            }
                            bestService = proxy;
                            bestScore = score;
                        }
                    }
                }
            }
        }

        if (attrsRef) CFRelease(attrsRef);
        IOObjectRelease(fbService);
        if (bestScore == 2) break;
    }

    IOObjectRelease(iterator);

    if (bestService == IO_OBJECT_NULL) {
        return NULL;
    }

    IOAVServiceRef avService = gIOAVServiceCreateWithService(kCFAllocatorDefault, bestService);
    IOObjectRelease(bestService);
    return avService;
}

DDCVCPValue DDCReadVCP(CGDirectDisplayID displayID, uint8_t vcpCode) {
    DDCVCPValue result = { 0, 0, false };
    IOAVServiceRef avService = CopyIOAVServiceForDisplay(displayID);
    if (!avService) return result;

    uint8_t request[4] = { 0x82, 0x01, vcpCode, 0x00 };
    request[3] = (uint8_t)(0x6E ^ 0x51 ^ request[0] ^ request[1] ^ request[2]);

    for (int attempt = 0; attempt < 3; attempt++) {
        // Sending the request twice (10ms apart) wakes up the DP AUX-to-I2C bridge on Apple Silicon.
        gIOAVServiceWriteI2C(avService, 0x37, 0x51, request, sizeof(request));
        usleep(10000);
        IOReturn writeStatus = gIOAVServiceWriteI2C(avService, 0x37, 0x51, request, sizeof(request));
        if (writeStatus != kIOReturnSuccess) {
            usleep(20000);
            continue;
        }

        usleep(50000);

        uint8_t reply[12];
        memset(reply, 0, sizeof(reply));
        IOReturn readStatus = gIOAVServiceReadI2C(avService, 0x37, 0x51, reply, sizeof(reply));
        if (readStatus != kIOReturnSuccess) {
            usleep(20000);
            continue;
        }

        // Standard DDC/CI VCP Feature Reply:
        // reply[0] = 0x6E, reply[1] = 0x88, reply[2] = 0x02 (Get VCP Reply),
        // reply[3] = 0x00 (No error), reply[4] = vcpCode,
        // reply[6..7] = max, reply[8..9] = current
        if (reply[2] == 0x02 && reply[3] == 0x00 && reply[4] == vcpCode) {
            uint16_t maxVal = ((uint16_t)reply[6] << 8) | (uint16_t)reply[7];
            uint16_t curVal = ((uint16_t)reply[8] << 8) | (uint16_t)reply[9];
            if (maxVal > 0 && curVal <= maxVal) {
                result.current = curVal;
                result.maximum = maxVal;
                result.success = true;
                break;
            }
        }
        usleep(25000);
    }

    CFRelease(avService);
    return result;
}

bool DDCWriteVCP(CGDirectDisplayID displayID, uint8_t vcpCode, uint16_t value) {
    IOAVServiceRef avService = CopyIOAVServiceForDisplay(displayID);
    if (!avService) return false;

    uint8_t packet[6] = {
        0x84,
        0x03,
        vcpCode,
        (uint8_t)((value >> 8) & 0xFF),
        (uint8_t)(value & 0xFF),
        0x00
    };
    packet[5] = (uint8_t)(0x6E ^ 0x51 ^ packet[0] ^ packet[1] ^ packet[2] ^ packet[3] ^ packet[4]);

    bool ok = false;
    for (int attempt = 0; attempt < 2; attempt++) {
        IOReturn status = gIOAVServiceWriteI2C(avService, 0x37, 0x51, packet, sizeof(packet));
        if (status == kIOReturnSuccess) {
            ok = true;
            break;
        }
        usleep(15000);
    }

    CFRelease(avService);
    return ok;
}

bool DisplayServicesReadBrightness(CGDirectDisplayID displayID, float *outBrightness) {
    if (!outBrightness) return false;
    LoadDisplayServicesSymbols();
    if (!gDisplayServicesGetBrightness) return false;
    return gDisplayServicesGetBrightness(displayID, outBrightness) == 0;
}

bool DisplayServicesWriteBrightness(CGDirectDisplayID displayID, float brightness) {
    LoadDisplayServicesSymbols();
    if (!gDisplayServicesSetBrightness) return false;
    float clamped = brightness < 0.0f ? 0.0f : (brightness > 1.0f ? 1.0f : brightness);
    return gDisplayServicesSetBrightness(displayID, clamped) == 0;
}
