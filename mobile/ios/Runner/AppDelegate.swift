import AVFoundation
import Flutter
import UIKit

@main
@objc class AppDelegate: FlutterAppDelegate, FlutterImplicitEngineDelegate {
  override func application(
    _ application: UIApplication,
    didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]?
  ) -> Bool {
    // antes do fim da abertura: é assim que chega o toque que abriu o app
    push.start()
    return super.application(application, didFinishLaunchingWithOptions: launchOptions)
  }

  /// Vivem enquanto o app: seguram os canais da idade (docs/05 §4.9.4) e da conta (§4.8.5).
  private var ageSignal: AgeSignalChannel?
  private var storeAccount: StoreAccountChannel?
  private var audio: FlutterMethodChannel?
  private var share: FlutterMethodChannel?
  private var inviteQr: InviteQrChannel?
  private let push = PushChannel()

  override func application(
    _ application: UIApplication,
    didRegisterForRemoteNotificationsWithDeviceToken deviceToken: Data
  ) {
    push.registered(deviceToken)
    super.application(
      application, didRegisterForRemoteNotificationsWithDeviceToken: deviceToken)
  }

  override func application(
    _ application: UIApplication,
    didFailToRegisterForRemoteNotificationsWithError error: Error
  ) {
    push.registrationFailed()
    super.application(application, didFailToRegisterForRemoteNotificationsWithError: error)
  }

  override func application(
    _ application: UIApplication,
    continue userActivity: NSUserActivity,
    restorationHandler: @escaping ([UIUserActivityRestoring]?) -> Void
  ) -> Bool {
    if InviteLinkChannel.shared.handle(userActivity: userActivity) {
      return true
    }
    return super.application(
      application, continue: userActivity, restorationHandler: restorationHandler)
  }

  func didInitializeImplicitFlutterEngine(_ engineBridge: FlutterImplicitEngineBridge) {
    GeneratedPluginRegistrant.register(with: engineBridge.pluginRegistry)
    let messenger = engineBridge.applicationRegistrar.messenger()
    ageSignal = AgeSignalChannel(messenger: messenger)
    storeAccount = StoreAccountChannel(messenger: messenger)
    push.register(messenger: messenger)
    InviteLinkChannel.shared.register(messenger: messenger)
    inviteQr = InviteQrChannel(messenger: messenger, presenter: AppDelegate.keyRoot)
    // Diz ao Dart se outro app está tocando áudio, para a trilha não tocar por cima (docs/05 §6).
    audio = FlutterMethodChannel(name: "limiar/audio", binaryMessenger: messenger)
    audio?.setMethodCallHandler { call, result in
      guard call.method == "otherAudioPlaying" else {
        return result(FlutterMethodNotImplemented)
      }
      result(AVAudioSession.sharedInstance().isOtherAudioPlaying)
    }
    // Folha de compartilhar do sistema, com o convite de amizade (docs/05 §4.12).
    share = FlutterMethodChannel(name: "limiar/share", binaryMessenger: messenger)
    share?.setMethodCallHandler { call, result in
      guard call.method == "text", let text = call.arguments as? String else {
        return result(FlutterMethodNotImplemented)
      }
      result(AppDelegate.presentShare(text))
    }
  }

  private static func keyRoot() -> UIViewController? {
    UIApplication.shared.connectedScenes
      .compactMap { $0 as? UIWindowScene }
      .flatMap { $0.windows }
      .first { $0.isKeyWindow }?.rootViewController
  }

  private static func presentShare(_ text: String) -> Bool {
    guard let root = keyRoot(), root.presentedViewController == nil else {
      return false
    }
    let sheet = UIActivityViewController(activityItems: [text], applicationActivities: nil)
    // no iPad a folha é um balão e precisa de um ponto de origem
    sheet.popoverPresentationController?.sourceView = root.view
    sheet.popoverPresentationController?.sourceRect = CGRect(
      x: root.view.bounds.midX, y: root.view.bounds.midY, width: 0, height: 0)
    sheet.popoverPresentationController?.permittedArrowDirections = []
    root.present(sheet, animated: true)
    return true
  }
}
