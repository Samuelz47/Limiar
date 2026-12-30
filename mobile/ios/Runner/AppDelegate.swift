import AVFoundation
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
  private var audio: FlutterMethodChannel?

  func didInitializeImplicitFlutterEngine(_ engineBridge: FlutterImplicitEngineBridge) {
    GeneratedPluginRegistrant.register(with: engineBridge.pluginRegistry)
    let messenger = engineBridge.applicationRegistrar.messenger()
    ageSignal = AgeSignalChannel(messenger: messenger)
    storeAccount = StoreAccountChannel(messenger: messenger)
    // Diz ao Dart se outro app está tocando áudio, para a trilha não tocar por cima (docs/05 §6).
    audio = FlutterMethodChannel(name: "limiar/audio", binaryMessenger: messenger)
    audio?.setMethodCallHandler { call, result in
      guard call.method == "otherAudioPlaying" else {
        return result(FlutterMethodNotImplemented)
      }
      result(AVAudioSession.sharedInstance().isOtherAudioPlaying)
    }
  }
}
