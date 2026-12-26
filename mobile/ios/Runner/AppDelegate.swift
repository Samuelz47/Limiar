import Flutter
import UIKit

@main
@objc class AppDelegate: FlutterAppDelegate, FlutterImplicitEngineDelegate {
  override func application(
    _ application: UIApplication,
    didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]?
  ) -> Bool {
    return super.application(application, didFinishLaunchingWithOptions: launchOptions)
  }

  /// Vivem enquanto o app: seguram os canais da idade (docs/05 §4.9.4) e da conta (§4.8.5).
  private var ageSignal: AgeSignalChannel?
  private var storeAccount: StoreAccountChannel?

  func didInitializeImplicitFlutterEngine(_ engineBridge: FlutterImplicitEngineBridge) {
    GeneratedPluginRegistrant.register(with: engineBridge.pluginRegistry)
    let messenger = engineBridge.applicationRegistrar.messenger()
    ageSignal = AgeSignalChannel(messenger: messenger)
    storeAccount = StoreAccountChannel(messenger: messenger)
  }
}
