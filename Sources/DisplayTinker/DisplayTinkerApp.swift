import AppKit
import SwiftUI

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)
    }
}

@main
struct DisplayTinkerApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @State private var manager = DisplayManager()

    var body: some Scene {
        MenuBarExtra("DisplayTinker", systemImage: "display") {
            ContentView(manager: manager)
        }
        .menuBarExtraStyle(.window)
    }
}
