import AppKit
import CryptoKit

/// Self-updates, like on Windows and Linux: the feed's packages.macos.json names the newest version, and
/// where its zip is with its size and SHA-256. A new version is downloaded in the background, and put in
/// place of this one by "Restart Now" or when TinyHand quits.
final class Updater: @unchecked Sendable { // its state is only touched on the main thread
    private struct Feed: Decodable {
        struct File: Decodable {
            let url: String
            let sha256: String
            let size: Int
        }
        let version: String
        let zip: File
    }

    private struct Problem: LocalizedError {
        let errorDescription: String?
        init(_ text: String) {
            errorDescription = text
        }
    }

    private static let releases = URL(string: "https://github.com/OmiChrome/tinyhand-win/releases/latest")!
    private static let autoKey = "autoUpdate"

    /// TH_UPDATE_FEED overrides the feed, for tests.
    private static var feed: URL {
        let base = ProcessInfo.processInfo.environment["TH_UPDATE_FEED"] ?? "https://omichrome.github.io/tinyhand-win/updates"
        return URL(string: base + "/packages.macos.json")!
    }

    private static var version: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
    }

    /// False for a dev build, straight from the disk image, or where only an administrator can write.
    static let isAvailable: Bool = {
        let path = Bundle.main.bundlePath
        return path.hasSuffix(".app") && !path.contains("/AppTranslocation/")
            && FileManager.default.isWritableFile(atPath: path)
            && FileManager.default.isWritableFile(atPath: (path as NSString).deletingLastPathComponent)
    }()

    /// While the pointer is on, a finished download doesn't put a window in the middle of a presentation.
    var isPresenting: () -> Bool = { false }

    private var timer: Timer?
    private var busy = false
    private var interactive = false
    private var ready: (version: String, app: URL)?

    var automaticallyChecks: Bool {
        get { UserDefaults.standard.object(forKey: Updater.autoKey) as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: Updater.autoKey) }
    }

    func start() {
        guard Updater.isAvailable, timer == nil else {
            return
        }
        let t = Timer(timeInterval: 6 * 60 * 60, repeats: true) { [weak self] _ in
            self?.automaticCheck()
        }
        t.tolerance = 10 * 60
        RunLoop.main.add(t, forMode: .common)
        timer = t
        DispatchQueue.main.asyncAfter(deadline: .now() + 20) { [weak self] in
            self?.automaticCheck()
        }
    }

    private func automaticCheck() {
        if automaticallyChecks, !isPresenting() {
            check()
        }
    }

    func checkForUpdates() {
        interactive = true
        check()
    }

    private func check() {
        if ready != nil {
            offer()
            return
        }
        guard !busy else {
            return
        }
        busy = true
        Task.detached(priority: .utility) { [weak self] in
            let result: Result<(version: String, app: URL)?, Error>
            do {
                result = .success(try await Updater.fetch())
            } catch {
                result = .failure(error)
            }
            DispatchQueue.main.async {
                self?.finished(result)
            }
        }
    }

    private func finished(_ result: Result<(version: String, app: URL)?, Error>) {
        busy = false
        switch result {
        case .success(let update?):
            Log.write("update \(update.version) downloaded")
            ready = update
            if interactive || !isPresenting() {
                offer()
            }
        case .success(nil):
            Log.write("update check: up to date")
            if interactive {
                Updater.tell("You're up to date", "TinyHand \(Updater.version) is the latest version.")
            }
        case .failure(let error):
            Log.write("update failed: \(error.localizedDescription)")
            if interactive {
                Updater.tell("Couldn't update", "TinyHand couldn't download the update. Check your connection and try again.")
            }
        }
        interactive = false
    }

    private static func fetch() async throws -> (version: String, app: URL)? {
        let session = URLSession(configuration: .ephemeral)
        defer { session.finishTasksAndInvalidate() }
        func checked(_ response: URLResponse) throws {
            guard (response as? HTTPURLResponse)?.statusCode == 200 else {
                throw Problem("the server didn't have \(response.url?.lastPathComponent ?? "it")")
            }
        }
        let (data, response) = try await session.data(from: feed)
        try checked(response)
        let latest = try JSONDecoder().decode(Feed.self, from: data)
        guard latest.version.compare(version, options: .numeric) == .orderedDescending else {
            return nil
        }
        guard let url = URL(string: latest.zip.url, relativeTo: feed) else {
            throw Problem("bad address in the feed")
        }
        Log.write("update \(latest.version) found; downloading")
        let (zip, zipResponse) = try await session.download(from: url)
        defer { try? FileManager.default.removeItem(at: zip) }
        try checked(zipResponse)
        let bytes = try Data(contentsOf: zip, options: .alwaysMapped)
        let hash = SHA256.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
        guard bytes.count == latest.zip.size, hash == latest.zip.sha256.lowercased() else {
            throw Problem("the download doesn't match its checksum")
        }
        // On the same disk as the app, so swapping them is a rename.
        let folder = try FileManager.default.url(for: .itemReplacementDirectory, in: .userDomainMask,
                                                 appropriateFor: Bundle.main.bundleURL, create: true)
        try run("/usr/bin/ditto", "-x", "-k", zip.path, folder.path)
        let app = folder.appendingPathComponent("TinyHand.app")
        try run("/usr/bin/codesign", "--verify", "--deep", "--strict", app.path)
        guard Bundle(url: app)?.bundleIdentifier == Bundle.main.bundleIdentifier else {
            throw Problem("the update isn't TinyHand")
        }
        return (latest.version, app)
    }

    private static func run(_ program: String, _ arguments: String...) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: program)
        process.arguments = arguments
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            throw Problem("\((program as NSString).lastPathComponent) ended with \(process.terminationStatus)")
        }
    }

    private func offer() {
        guard let update = ready else {
            return
        }
        let alert = NSAlert()
        alert.messageText = "TinyHand \(update.version) is ready"
        alert.informativeText = "Restart TinyHand to finish updating. If you choose Later, it updates when TinyHand quits. "
            + "macOS asks you to allow Accessibility again for the new version."
        alert.addButton(withTitle: "Restart Now")
        alert.addButton(withTitle: "Later").keyEquivalent = "\u{1b}"
        // macOS may refuse to bring a background app forward, so keep the question above other windows.
        alert.window.level = .floating
        // Quitting, logging out or shutting down doesn't have to wait for an answer.
        alert.window.preventsApplicationTerminationWhenModal = false
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else {
            return
        }
        if install() {
            Updater.startAfterExit()
            NSApp.terminate(nil)
            return
        }
        Updater.tell("Couldn't update", "macOS didn't let TinyHand replace itself. Download the new version and drag it to Applications.")
        NSWorkspace.shared.open(Updater.releases)
    }

    /// Puts a downloaded update in place, if there is one. This copy keeps running until it quits.
    @discardableResult
    func install() -> Bool {
        guard let update = ready else {
            return false
        }
        ready = nil
        do {
            _ = try FileManager.default.replaceItemAt(Bundle.main.bundleURL, withItemAt: update.app)
            try? FileManager.default.removeItem(at: update.app.deletingLastPathComponent())
            Log.write("update \(update.version) installed")
        } catch {
            Log.write("install failed: \(error.localizedDescription)")
            return false
        }
        // The permission belongs to the exact old program. Its leftover switch would look on but do
        // nothing, so remove it; the welcome window asks again.
        if let id = Bundle.main.bundleIdentifier {
            try? Updater.run("/usr/bin/tccutil", "reset", "Accessibility", id)
        }
        return true
    }

    private static func startAfterExit() {
        let wait = "i=0; while kill -0 \"$1\" 2>/dev/null && [ $i -lt 100 ]; do sleep 0.1; i=$((i+1)); done; exec open \"$2\""
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", wait, "sh", String(getpid()), Bundle.main.bundlePath]
        try? process.run()
    }

    private static func tell(_ title: String, _ text: String) {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = text
        alert.window.level = .floating
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }
}
