import Flutter
import UIKit
import UserNotifications

/// Canal `limiar/push` (docs/03 §3.11.3): permissão, token da APNs e toque na notificação, sem Firebase.
///
/// Desligado enquanto `LimiarPushEnabled` não for `YES` no Info.plist: responde "unavailable" e não toca
/// em nada do sistema. Token e carga nunca vão para log.
final class PushChannel: NSObject, UNUserNotificationCenterDelegate {
  private var channel: FlutterMethodChannel?
  /// Toque ainda não buscado pelo Dart, inclusive o que abriu o app.
  private var tap: [String: Any]?
  private var token: String?
  private var waiting: [FlutterResult] = []

  /// `production` ou `sandbox`; `nil` com o push desligado ou sem a capability no perfil.
  private lazy var environment: String? = {
    guard Bundle.main.object(forInfoDictionaryKey: "LimiarPushEnabled") as? String == "YES" else {
      return nil
    }
    return PushChannel.signedEnvironment()
  }()

  /// Tem de rodar antes do fim de `didFinishLaunching`.
  func start() {
    guard environment != nil else { return }
    UNUserNotificationCenter.current().delegate = self
  }

  func register(messenger: FlutterBinaryMessenger) {
    let channel = FlutterMethodChannel(name: "limiar/push", binaryMessenger: messenger)
    channel.setMethodCallHandler { [weak self] call, result in
      guard let self else { return result(nil) }
      self.handle(call, result: result)
    }
    self.channel = channel
  }

  private func handle(_ call: FlutterMethodCall, result: @escaping FlutterResult) {
    switch call.method {
    case "permission":
      permission(result)
    case "requestPermission":
      guard environment != nil else { return result("unavailable") }
      UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) {
        [weak self] _, _ in
        DispatchQueue.main.async { self?.permission(result) }
      }
    case "openSettings":
      openSettings(result)
    case "token":
      guard environment != nil else { return result(nil) }
      waiting.append(result)
      // a Apple manda pedir a cada abertura; responde em `registered` ou `registrationFailed`
      UIApplication.shared.registerForRemoteNotifications()
    case "deleteToken":
      if environment != nil { UIApplication.shared.unregisterForRemoteNotifications() }
      token = nil
      result(true)
    case "takeTap":
      result(tap)
      tap = nil
    default:
      result(FlutterMethodNotImplemented)
    }
  }

  // MARK: token

  func registered(_ deviceToken: Data) {
    let value = deviceToken.map { String(format: "%02x", $0) }.joined()
    let changed = token != value
    token = value
    answer(environment.map { ["token": value, "environment": $0] })
    if changed { channel?.invokeMethod("tokenChanged", arguments: nil) }
  }

  func registrationFailed() {
    answer(nil)
  }

  private func answer(_ value: [String: String]?) {
    let waiting = self.waiting
    self.waiting = []
    waiting.forEach { $0(value) }
  }

  /// O ambiente vem da assinatura que está no aparelho, não do tipo de build: um arquivo exportado para a
  /// loja troca `development` por `production`. Sem perfil embutido, o app veio da App Store ou TestFlight.
  private static func signedEnvironment() -> String? {
    #if targetEnvironment(simulator)
      return "sandbox"
    #else
      guard let url = Bundle.main.url(forResource: "embedded", withExtension: "mobileprovision")
      else { return "production" }
      guard let data = try? Data(contentsOf: url),
        let start = data.range(of: Data("<?xml".utf8)),
        let end = data.range(of: Data("</plist>".utf8), in: start.lowerBound..<data.endIndex),
        let plist = try? PropertyListSerialization.propertyList(
          from: data.subdata(in: start.lowerBound..<end.upperBound), format: nil),
        let entitlements = (plist as? [String: Any])?["Entitlements"] as? [String: Any]
      else { return nil }
      switch entitlements["aps-environment"] as? String {
      case "development": return "sandbox"
      case "production": return "production"
      default: return nil
      }
    #endif
  }

  // MARK: permissão

  private func permission(_ result: @escaping FlutterResult) {
    guard environment != nil else { return result("unavailable") }
    UNUserNotificationCenter.current().getNotificationSettings { settings in
      let value: String
      switch settings.authorizationStatus {
      case .notDetermined: value = "notDetermined"
      case .denied: value = "denied"
      case .authorized, .provisional, .ephemeral: value = "granted"
      @unknown default: value = "denied"
      }
      DispatchQueue.main.async { result(value) }
    }
  }

  private func openSettings(_ result: @escaping FlutterResult) {
    let page: String
    if #available(iOS 16.0, *) {
      page = UIApplication.openNotificationSettingsURLString
    } else {
      page = UIApplication.openSettingsURLString
    }
    guard let url = URL(string: page) else { return result(false) }
    UIApplication.shared.open(url) { result($0) }
  }

  // MARK: notificação

  /// Só guarda a carga. O Dart a valida e busca o convite depois da idade e da sessão.
  func userNotificationCenter(
    _ center: UNUserNotificationCenter,
    didReceive response: UNNotificationResponse,
    withCompletionHandler completionHandler: @escaping () -> Void
  ) {
    if response.actionIdentifier == UNNotificationDefaultActionIdentifier {
      var payload: [String: Any] = [:]
      for (key, value) in response.notification.request.content.userInfo {
        guard let key = key as? String, key != "aps" else { continue }
        // valor que não é texto segue vazio, e o Dart recusa a carga inteira
        payload[key] = value as? String ?? NSNull()
      }
      tap = payload
      channel?.invokeMethod("tapped", arguments: nil)
    }
    completionHandler()
  }

  /// App aberto: não mostra nada, o app relê os convites.
  func userNotificationCenter(
    _ center: UNUserNotificationCenter,
    willPresent notification: UNNotification,
    withCompletionHandler completionHandler:
      @escaping (UNNotificationPresentationOptions) -> Void
  ) {
    channel?.invokeMethod("received", arguments: nil)
    completionHandler([])
  }
}
