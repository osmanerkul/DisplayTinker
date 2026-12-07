import CoreGraphics
import Foundation

struct DisplayModeEntry: Identifiable, Hashable, @unchecked Sendable {
    let id: String
    let width: Int
    let height: Int
    let pixelWidth: Int
    let pixelHeight: Int
    let isHiDPI: Bool
    let refreshRate: Double
    let cgMode: CGDisplayMode

    var resolutionKey: ResolutionKey {
        ResolutionKey(width: width, height: height, isHiDPI: isHiDPI)
    }

    var refreshRateKey: Int {
        Int((refreshRate * 100).rounded())
    }

    var refreshRateLabel: String {
        if abs(refreshRate - refreshRate.rounded()) < 0.05 {
            return "\(Int(refreshRate.rounded())) Hz"
        }
        return String(format: "%.2f Hz", refreshRate)
    }

    static func == (lhs: DisplayModeEntry, rhs: DisplayModeEntry) -> Bool {
        lhs.id == rhs.id
    }

    func hash(into hasher: inout Hasher) {
        hasher.combine(id)
    }
}

struct ResolutionKey: Identifiable, Hashable, Sendable {
    let width: Int
    let height: Int
    let isHiDPI: Bool

    var id: String {
        "\(width)x\(height)-\(isHiDPI ? "hidpi" : "lodpi")"
    }

    var label: String {
        "\(width) × \(height)"
    }
}

enum BrightnessSourceKind: Sendable, Equatable {
    case ddc
    case displayServices
    case unsupported

    var label: String {
        switch self {
        case .ddc:
            return "DDC/CI (Monitor)"
        case .displayServices:
            return "Apple Display"
        case .unsupported:
            return "Unavailable"
        }
    }
}

struct MonitorInfo: Identifiable, @unchecked Sendable {
    let id: CGDirectDisplayID
    var name: String
    var isMain: Bool
    var isBuiltin: Bool

    var modes: [DisplayModeEntry]
    var currentResolution: ResolutionKey?
    var currentRefreshRateKey: Int?

    var brightnessFraction: Double?
    var brightnessCurrentRaw: UInt16?
    var brightnessMaxRaw: UInt16?
    var brightnessSource: BrightnessSourceKind
    var isReadingBrightness: Bool = false

    var availableResolutions: [ResolutionKey] {
        var seen = Set<ResolutionKey>()
        var result: [ResolutionKey] = []
        for mode in modes {
            let key = mode.resolutionKey
            if seen.insert(key).inserted {
                result.append(key)
            }
        }
        return result.sorted { lhs, rhs in
            if lhs.width != rhs.width { return lhs.width > rhs.width }
            if lhs.height != rhs.height { return lhs.height > rhs.height }
            return lhs.isHiDPI && !rhs.isHiDPI
        }
    }

    func availableRefreshRates(for resolution: ResolutionKey?) -> [DisplayModeEntry] {
        guard let resolution else { return [] }
        var seen = Set<Int>()
        var result: [DisplayModeEntry] = []
        for mode in modes where mode.resolutionKey == resolution {
            if seen.insert(mode.refreshRateKey).inserted {
                result.append(mode)
            }
        }
        return result.sorted { $0.refreshRate > $1.refreshRate }
    }
}
