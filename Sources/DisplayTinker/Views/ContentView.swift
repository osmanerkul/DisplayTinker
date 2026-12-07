import AppKit
import SwiftUI

struct ContentView: View {
    let manager: DisplayManager

    var body: some View {
        VStack(spacing: 0) {
            // Top bar header (MenuBarExtra window has no standard titlebar)
            HStack {
                HStack(spacing: 6) {
                    Image(systemName: "display")
                        .foregroundStyle(Color.accentColor)
                    Text("DisplayTinker")
                        .font(.headline)
                }

                Spacer()

                Button {
                    manager.refreshAll()
                } label: {
                    Image(systemName: "arrow.clockwise")
                        .font(.subheadline)
                }
                .buttonStyle(.borderless)
                .keyboardShortcut("r", modifiers: .command)
                .help("Refresh displays and re-read brightness from monitors (⌘R)")
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 12)

            Divider()

            if let error = manager.lastError {
                HStack(spacing: 8) {
                    Image(systemName: "exclamationmark.triangle.fill")
                        .foregroundStyle(.yellow)
                    Text(error)
                        .font(.caption)
                    Spacer()
                    Button("Dismiss") {
                        manager.lastError = nil
                    }
                    .buttonStyle(.borderless)
                    .font(.caption)
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.yellow.opacity(0.12))
            }

            if manager.monitors.isEmpty {
                ContentUnavailableView(
                    "No Active Displays Found",
                    systemImage: "display.trianglebadge.exclamationmark",
                    description: Text("Connect a display and click Refresh.")
                )
                .frame(height: 180)
            } else if manager.monitors.count <= 3 {
                monitorList
                    .padding(14)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                ScrollView {
                    monitorList
                        .padding(14)
                }
                .frame(height: 500)
            }

            Divider()

            HStack(spacing: 12) {
                Toggle("Launch at Login", isOn: Binding(
                    get: { manager.launchAtLogin },
                    set: { manager.setLaunchAtLogin($0) }
                ))
                .toggleStyle(.checkbox)
                .controlSize(.small)
                .font(.caption)
                .foregroundStyle(.secondary)

                Spacer()

                Text("\(manager.monitors.count) \(manager.monitors.count == 1 ? "display" : "displays")")
                    .font(.caption)
                    .foregroundStyle(.tertiary)

                Button("Quit") {
                    NSApp.terminate(nil)
                }
                .buttonStyle(.borderless)
                .font(.caption)
                .foregroundStyle(.secondary)
                .keyboardShortcut("q", modifiers: .command)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 9)
        }
        .frame(width: 510)
        .fixedSize(horizontal: false, vertical: true)
    }

    private var monitorList: some View {
        VStack(spacing: 12) {
            ForEach(manager.monitors) { monitor in
                DisplayCardView(
                    monitor: monitor,
                    onSelectResolution: { resolution in
                        manager.setResolution(resolution, for: monitor.id)
                    },
                    onSelectRefreshRate: { mode in
                        manager.setRefreshRate(mode, for: monitor.id)
                    },
                    onChangeBrightness: { value in
                        manager.setBrightness(value, for: monitor.id)
                    },
                    onRefreshBrightness: {
                        manager.readBrightnessFromMonitor(
                            displayID: monitor.id,
                            isBuiltin: monitor.isBuiltin
                        )
                    }
                )
            }
        }
    }
}
