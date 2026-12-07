import AppKit
import CoreGraphics
import Foundation
import Observation
import ServiceManagement

@MainActor
@Observable
final class DisplayManager {
    var monitors: [MonitorInfo] = []
    var lastError: String?
    var launchAtLogin: Bool = SMAppService.mainApp.status == .enabled

    private var brightnessTasks: [CGDirectDisplayID: Task<Void, Never>] = [:]
    private var reconfigTask: Task<Void, Never>?
    private var reconfigCallbackRegistered = false

    init() {
        registerReconfigurationCallback()
        refreshAll()
    }

    func refreshAll() {
        lastError = nil
        let activeIDs = fetchActiveDisplayIDs()
        let screenNames = fetchScreenNames()

        var updated: [MonitorInfo] = []
        for displayID in activeIDs {
            let isMain = CGDisplayIsMain(displayID) != 0
            let isBuiltin = CGDisplayIsBuiltin(displayID) != 0
            let name = screenNames[displayID] ?? (isBuiltin ? "Built-in Display" : "External Display \(displayID)")

            let modes = fetchModes(for: displayID)
            let currentCGMode = CGDisplayCopyDisplayMode(displayID)
            let currentEntry = currentCGMode.map { makeModeEntry(from: $0) }

            // Preserve existing brightness reading while refreshing so the slider doesn't jump
            let existing = monitors.first(where: { $0.id == displayID })

            let info = MonitorInfo(
                id: displayID,
                name: name,
                isMain: isMain,
                isBuiltin: isBuiltin,
                modes: modes,
                currentResolution: currentEntry?.resolutionKey,
                currentRefreshRateKey: currentEntry?.refreshRateKey,
                brightnessFraction: existing?.brightnessFraction,
                brightnessCurrentRaw: existing?.brightnessCurrentRaw,
                brightnessMaxRaw: existing?.brightnessMaxRaw,
                brightnessSource: existing?.brightnessSource ?? .unsupported,
                isReadingBrightness: true
            )
            updated.append(info)
        }

        // Put Main display first, then sort by name
        monitors = updated.sorted { lhs, rhs in
            if lhs.isMain != rhs.isMain { return lhs.isMain }
            return lhs.name.localizedCaseInsensitiveCompare(rhs.name) == .orderedAscending
        }

        for monitor in monitors {
            readBrightnessFromMonitor(displayID: monitor.id, isBuiltin: monitor.isBuiltin)
        }
    }

    func readBrightnessFromMonitor(displayID: CGDirectDisplayID, isBuiltin: Bool) {
        if let index = monitors.firstIndex(where: { $0.id == displayID }) {
            monitors[index].isReadingBrightness = true
        }

        Task {
            let reading = await DDCService.shared.readBrightness(for: displayID, isBuiltin: isBuiltin)
            guard let index = monitors.firstIndex(where: { $0.id == displayID }) else { return }

            monitors[index].isReadingBrightness = false
            if let reading {
                monitors[index].brightnessFraction = reading.fraction
                monitors[index].brightnessCurrentRaw = reading.currentRaw
                monitors[index].brightnessMaxRaw = reading.maximumRaw
                monitors[index].brightnessSource = reading.source
            } else {
                monitors[index].brightnessFraction = nil
                monitors[index].brightnessCurrentRaw = nil
                monitors[index].brightnessMaxRaw = nil
                monitors[index].brightnessSource = .unsupported
            }
        }
    }

    func setResolution(_ resolution: ResolutionKey, for displayID: CGDirectDisplayID) {
        guard let monitor = monitors.first(where: { $0.id == displayID }) else { return }
        let candidates = monitor.availableRefreshRates(for: resolution)
        guard !candidates.isEmpty else { return }

        let targetMode: DisplayModeEntry
        if let currentRate = monitor.currentRefreshRateKey,
           let exactMatch = candidates.first(where: { $0.refreshRateKey == currentRate }) {
            targetMode = exactMatch
        } else {
            targetMode = candidates[0] // Highest available refresh rate
        }

        applyDisplayMode(targetMode, to: displayID)
    }

    func setRefreshRate(_ mode: DisplayModeEntry, for displayID: CGDirectDisplayID) {
        applyDisplayMode(mode, to: displayID)
    }

    func setBrightness(_ fraction: Double, for displayID: CGDirectDisplayID) {
        guard let index = monitors.firstIndex(where: { $0.id == displayID }) else { return }
        let clamped = max(0.0, min(1.0, fraction))
        let source = monitors[index].brightnessSource
        let maxRaw = monitors[index].brightnessMaxRaw ?? 100

        monitors[index].brightnessFraction = clamped
        if source == .ddc {
            monitors[index].brightnessCurrentRaw = UInt16((clamped * Double(maxRaw)).rounded())
        }

        brightnessTasks[displayID]?.cancel()
        brightnessTasks[displayID] = Task {
            try? await Task.sleep(for: .milliseconds(45))
            guard !Task.isCancelled else { return }
            let writtenRaw = await DDCService.shared.writeBrightness(
                clamped,
                for: displayID,
                source: source,
                maximumRaw: maxRaw
            )
            if let writtenRaw, let idx = monitors.firstIndex(where: { $0.id == displayID }) {
                monitors[idx].brightnessCurrentRaw = writtenRaw
            }
        }
    }

    func setLaunchAtLogin(_ enabled: Bool) {
        do {
            if enabled {
                try SMAppService.mainApp.register()
            } else {
                try SMAppService.mainApp.unregister()
            }
            launchAtLogin = SMAppService.mainApp.status == .enabled
            lastError = nil
        } catch {
            launchAtLogin = SMAppService.mainApp.status == .enabled
            lastError = "Launch at Login failed: \(error.localizedDescription)"
        }
    }

    // MARK: - Private Helpers

    private func applyDisplayMode(_ mode: DisplayModeEntry, to displayID: CGDirectDisplayID) {
        var config: CGDisplayConfigRef?
        let beginStatus = CGBeginDisplayConfiguration(&config)
        guard beginStatus == .success, let config else {
            lastError = "Failed to begin display configuration (\(beginStatus.rawValue))."
            return
        }

        let configureStatus = CGConfigureDisplayWithDisplayMode(config, displayID, mode.cgMode, nil)
        guard configureStatus == .success else {
            CGCancelDisplayConfiguration(config)
            lastError = "Failed to configure display mode (\(configureStatus.rawValue))."
            return
        }

        let completeStatus = CGCompleteDisplayConfiguration(config, .permanently)
        guard completeStatus == .success else {
            lastError = "Failed to apply display configuration (\(completeStatus.rawValue))."
            return
        }

        lastError = nil
        if let index = monitors.firstIndex(where: { $0.id == displayID }) {
            monitors[index].currentResolution = mode.resolutionKey
            monitors[index].currentRefreshRateKey = mode.refreshRateKey
        }
    }

    private func fetchActiveDisplayIDs() -> [CGDirectDisplayID] {
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(0, nil, &count) == .success, count > 0 else {
            return []
        }
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        guard CGGetActiveDisplayList(count, &ids, &count) == .success else {
            return []
        }
        return Array(ids.prefix(Int(count)))
    }

    private func fetchScreenNames() -> [CGDirectDisplayID: String] {
        var map: [CGDirectDisplayID: String] = [:]
        for screen in NSScreen.screens {
            if let number = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber {
                let id = CGDirectDisplayID(number.uint32Value)
                map[id] = screen.localizedName
            }
        }
        return map
    }

    private func fetchModes(for displayID: CGDirectDisplayID) -> [DisplayModeEntry] {
        let options = [kCGDisplayShowDuplicateLowResolutionModes: kCFBooleanTrue] as CFDictionary
        guard let cgModes = CGDisplayCopyAllDisplayModes(displayID, options) as? [CGDisplayMode] else {
            return []
        }

        var entries: [DisplayModeEntry] = []
        var seen = Set<String>()

        for mode in cgModes where mode.isUsableForDesktopGUI() {
            let entry = makeModeEntry(from: mode)
            if seen.insert(entry.id).inserted {
                entries.append(entry)
            }
        }
        return entries
    }

    private func makeModeEntry(from mode: CGDisplayMode) -> DisplayModeEntry {
        let width = mode.width
        let height = mode.height
        let pixelWidth = mode.pixelWidth
        let pixelHeight = mode.pixelHeight
        let isHiDPI = pixelWidth > width
        let refreshRate = mode.refreshRate > 0 ? mode.refreshRate : 60.0
        let rateKey = Int((refreshRate * 100).rounded())
        let id = "\(width)x\(height)-\(isHiDPI ? "hi" : "lo")-\(rateKey)"

        return DisplayModeEntry(
            id: id,
            width: width,
            height: height,
            pixelWidth: pixelWidth,
            pixelHeight: pixelHeight,
            isHiDPI: isHiDPI,
            refreshRate: refreshRate,
            cgMode: mode
        )
    }

    private func scheduleReconfigRefresh() {
        reconfigTask?.cancel()
        reconfigTask = Task {
            // Wait briefly for macOS & newly plugged-in monitor DDC/CI to finish initializing.
            try? await Task.sleep(for: .milliseconds(600))
            guard !Task.isCancelled else { return }
            refreshAll()
        }
    }

    private func registerReconfigurationCallback() {
        guard !reconfigCallbackRegistered else { return }
        reconfigCallbackRegistered = true

        let pointer = Unmanaged.passUnretained(self).toOpaque()
        CGDisplayRegisterReconfigurationCallback({ _, flags, userInfo in
            guard let userInfo else { return }
            // Ignore beginConfiguration transient notification
            if flags.contains(.beginConfigurationFlag) { return }
            let manager = Unmanaged<DisplayManager>.fromOpaque(userInfo).takeUnretainedValue()
            Task { @MainActor in
                manager.scheduleReconfigRefresh()
            }
        }, pointer)
    }
}
