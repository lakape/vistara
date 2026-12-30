import UIKit

/// What this app uses of UnityFramework and its UnityAppController. They are looked up while the app runs, so it also builds without them.
@objc private protocol UnityFramework {
    func setDataBundleId(_ id: UnsafePointer<CChar>)
    @objc(runEmbeddedWithArgc:argv:appLaunchOpts:)
    func run(_ count: Int32, _ arguments: UnsafeMutablePointer<UnsafeMutablePointer<CChar>?>, _ options: [AnyHashable: Any]?)
    func pause(_ paused: Bool)
    func unloadApplication()
    func appController() -> UnityController?
}

@objc private protocol UnityController {
    var window: UIWindow? { get }
    func applicationWillResignActive(_ application: UIApplication)
    func applicationDidEnterBackground(_ application: UIApplication)
    func applicationWillEnterForeground(_ application: UIApplication)
    func applicationDidBecomeActive(_ application: UIApplication)
    func applicationDidReceiveMemoryWarning(_ application: UIApplication)
}

/// The framework that `ios/unity` builds. It draws into a window of its own above the one of the app.
@MainActor
final class UnityPart {
    static let shared = UnityPart()

    private nonisolated static let place = Bundle.main.privateFrameworksURL?.appending(path: "UnityFramework.framework")
    nonisolated static var isBuiltIn: Bool { place.map { FileManager.default.fileExists(atPath: $0.appending(path: "UnityFramework").path) } ?? false }

    private var framework: UnityFramework?
    private var observers: [NSObjectProtocol] = []
    private var ended: (() -> Void)?

    var window: UIWindow? { framework?.appController()?.window }

    /// Shows the home. False if the framework cannot be loaded.
    func start() -> Bool {
        guard let framework = framework ?? load() else { return false }
        framework.run(CommandLine.argc, CommandLine.unsafeArgv, nil)
        follow()
        return true
    }

    private func load() -> UnityFramework? {
        guard let bundle = Self.place.flatMap(Bundle.init(url:)), bundle.load(), let id = bundle.bundleIdentifier,
              let type = bundle.principalClass as? NSObject.Type, type.responds(to: NSSelectorFromString("getInstance")),
              let instance = type.perform(NSSelectorFromString("getInstance"))?.takeUnretainedValue() else { return nil }
        let framework = unsafeBitCast(instance, to: UnityFramework.self)
        framework.setDataBundleId(id)
        self.framework = framework
        return framework
    }

    /// Ends the scene and frees most of its memory. The framework itself stays loaded, and can start again.
    func stop(_ done: @escaping () -> Void) {
        guard let framework else { return done() }
        observers.forEach(NotificationCenter.default.removeObserver)
        observers = [NotificationCenter.default.addObserver(forName: .init("kUnityDidUnload"), object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.didStop() }
        }]
        ended = done
        window?.isHidden = true
        // What is being changed is kept, see OnApplicationPause in Follower.cs.
        framework.pause(true)
        framework.unloadApplication()
    }

    private func didStop() {
        observers.forEach(NotificationCenter.default.removeObserver)
        observers = []
        let done = ended
        ended = nil
        done?()
    }

    /// Unity hears this from the delegate of the app otherwise, which belongs to SwiftUI here.
    private func follow() {
        func pass(_ name: Notification.Name, _ message: @escaping (UnityController) -> (UIApplication) -> Void) -> NSObjectProtocol {
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    if let controller = self?.framework?.appController() { message(controller)(.shared) }
                }
            }
        }
        observers = [
            pass(UIApplication.willResignActiveNotification) { $0.applicationWillResignActive },
            pass(UIApplication.didEnterBackgroundNotification) { $0.applicationDidEnterBackground },
            pass(UIApplication.willEnterForegroundNotification) { $0.applicationWillEnterForeground },
            pass(UIApplication.didBecomeActiveNotification) { $0.applicationDidBecomeActive },
            pass(UIApplication.didReceiveMemoryWarningNotification) { $0.applicationDidReceiveMemoryWarning },
        ]
    }
}
