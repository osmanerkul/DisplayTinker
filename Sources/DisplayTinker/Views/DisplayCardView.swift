import SwiftUI

struct DisplayCardView: View {
    let monitor: MonitorInfo
    let onSelectResolution: (ResolutionKey) -> Void
    let onSelectRefreshRate: (DisplayModeEntry) -> Void
    let onChangeBrightness: (Double) -> Void
    let onRefreshBrightness: () -> Void

    private var resolutionBinding: Binding<ResolutionKey?> {
        Binding(
            get: { monitor.currentResolution },
            set: { newValue in
                if let newValue {
                    onSelectResolution(newValue)
                }
            }
        )
    }

    private var refreshRateBinding: Binding<Int?> {
        Binding(
            get: { monitor.currentRefreshRateKey },
            set: { newKey in
                guard let newKey else { return }
                let rates = monitor.availableRefreshRates(for: monitor.currentResolution)
                if let match = rates.first(where: { $0.refreshRateKey == newKey }) {
                    onSelectRefreshRate(match)
                }
            }
        )
    }

    private var brightnessBinding: Binding<Double> {
        Binding(
            get: { monitor.brightnessFraction ?? 0.5 },
            set: { newValue in
                onChangeBrightness(newValue)
            }
        )
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            headerView
            Divider()
            controlsGrid
        }
        .padding(16)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Color(nsColor: .controlBackgroundColor))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(Color(nsColor: .separatorColor).opacity(0.6), lineWidth: 1)
        )
    }

    private var headerView: some View {
        HStack(spacing: 10) {
            Image(systemName: monitor.isBuiltin ? "laptopcomputer" : "display")
                .font(.title2)
                .foregroundStyle(.secondary)
                .frame(width: 28)

            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(monitor.name)
                        .font(.headline)

                    if monitor.isMain {
                        Text("Main")
                            .font(.caption2.weight(.semibold))
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(Capsule().fill(Color.accentColor.opacity(0.15)))
                            .foregroundStyle(Color.accentColor)
                    }
                }

                if let res = monitor.currentResolution {
                    let rateText = monitor.availableRefreshRates(for: res)
                        .first(where: { $0.refreshRateKey == monitor.currentRefreshRateKey })?
                        .refreshRateLabel ?? ""
                    Text("\(res.label)\(res.isHiDPI ? " HiDPI" : "")\(rateText.isEmpty ? "" : " • \(rateText)")")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }

            Spacer()

            if monitor.brightnessSource != .unsupported {
                Text(monitor.brightnessSource.label)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 3)
                    .background(Capsule().fill(Color(nsColor: .quaternaryLabelColor).opacity(0.2)))
            }
        }
    }

    private var controlsGrid: some View {
        VStack(spacing: 12) {
            // Resolution
            HStack {
                Text("Resolution")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .frame(width: 96, alignment: .leading)

                Picker("Resolution", selection: resolutionBinding) {
                    ForEach(monitor.availableResolutions) { res in
                        Text(res.isHiDPI ? "\(res.label) (HiDPI)" : res.label)
                            .tag(Optional(res))
                    }
                }
                .labelsHidden()
                .frame(maxWidth: .infinity, alignment: .leading)
            }

            // Refresh Rate
            let refreshRates = monitor.availableRefreshRates(for: monitor.currentResolution)
            HStack {
                Text("Refresh Rate")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .frame(width: 96, alignment: .leading)

                Picker("Refresh Rate", selection: refreshRateBinding) {
                    ForEach(refreshRates) { mode in
                        Text(mode.refreshRateLabel)
                            .tag(Optional(mode.refreshRateKey))
                    }
                }
                .labelsHidden()
                .disabled(refreshRates.isEmpty)
                .frame(maxWidth: .infinity, alignment: .leading)
            }

            // Brightness
            HStack(spacing: 8) {
                Text("Brightness")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .frame(width: 96, alignment: .leading)

                if monitor.isReadingBrightness && monitor.brightnessFraction == nil {
                    ProgressView()
                        .controlSize(.small)
                    Text("Reading from monitor...")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    Spacer()
                } else if let fraction = monitor.brightnessFraction {
                    Image(systemName: "sun.min")
                        .font(.caption)
                        .foregroundStyle(.secondary)

                    Slider(value: brightnessBinding, in: 0...1)

                    Image(systemName: "sun.max")
                        .font(.caption)
                        .foregroundStyle(.secondary)

                    Text(brightnessText(fraction: fraction))
                        .font(.caption.monospacedDigit())
                        .foregroundStyle(.secondary)
                        .frame(width: 68, alignment: .trailing)

                    Button(action: onRefreshBrightness) {
                        Image(systemName: "arrow.clockwise")
                            .font(.caption)
                    }
                    .buttonStyle(.borderless)
                    .help("Re-read brightness from monitor")
                } else {
                    Text("DDC/CI unavailable")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    Spacer()
                    Button("Retry", action: onRefreshBrightness)
                        .controlSize(.small)
                }
            }
        }
    }

    private func brightnessText(fraction: Double) -> String {
        let pct = Int((fraction * 100).rounded())
        if let cur = monitor.brightnessCurrentRaw, let max = monitor.brightnessMaxRaw, max != 100 {
            return "\(pct)% (\(cur)/\(max))"
        }
        return "\(pct)%"
    }
}
