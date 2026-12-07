import CDDC
import CoreGraphics
import Foundation

struct BrightnessReading: Sendable {
    let fraction: Double
    let currentRaw: UInt16?
    let maximumRaw: UInt16?
    let source: BrightnessSourceKind
}

actor DDCService {
    static let shared = DDCService()

    private let brightnessVCP: UInt8 = 0x10

    func readBrightness(for displayID: CGDirectDisplayID, isBuiltin: Bool) -> BrightnessReading? {
        if isBuiltin {
            var value: Float = 0
            if DisplayServicesReadBrightness(displayID, &value) {
                return BrightnessReading(
                    fraction: Double(max(0, min(1, value))),
                    currentRaw: nil,
                    maximumRaw: nil,
                    source: .displayServices
                )
            }
            return nil
        }

        let vcp = DDCReadVCP(displayID, brightnessVCP)
        if vcp.success, vcp.maximum > 0 {
            let fraction = Double(vcp.current) / Double(vcp.maximum)
            return BrightnessReading(
                fraction: max(0, min(1, fraction)),
                currentRaw: vcp.current,
                maximumRaw: vcp.maximum,
                source: .ddc
            )
        }

        // Fallback for Apple external displays (Studio Display / Pro Display XDR)
        var value: Float = 0
        if DisplayServicesReadBrightness(displayID, &value) {
            return BrightnessReading(
                fraction: Double(max(0, min(1, value))),
                currentRaw: nil,
                maximumRaw: nil,
                source: .displayServices
            )
        }

        return nil
    }

    @discardableResult
    func writeBrightness(
        _ fraction: Double,
        for displayID: CGDirectDisplayID,
        source: BrightnessSourceKind,
        maximumRaw: UInt16
    ) -> UInt16? {
        let clamped = max(0.0, min(1.0, fraction))
        switch source {
        case .displayServices:
            _ = DisplayServicesWriteBrightness(displayID, Float(clamped))
            return nil
        case .ddc:
            let maxVal = maximumRaw > 0 ? maximumRaw : 100
            let raw = UInt16((clamped * Double(maxVal)).rounded())
            _ = DDCWriteVCP(displayID, brightnessVCP, raw)
            return raw
        case .unsupported:
            return nil
        }
    }
}
