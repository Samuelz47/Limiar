import Flutter
import Foundation

/// Canal `limiar/invite_links` (S1-T9b): recebe Universal Links na abertura e em segundo plano e
/// guarda apenas o último link válido até o Dart buscá-lo com `takeLink`. O código nunca vai para log.
final class InviteLinkChannel {
  static let shared = InviteLinkChannel()

  private var channel: FlutterMethodChannel?
  private var pending: String?
  /// Guarda referência ao próprio objeto para evitar colisão de endereço liberado (SEC-S1-135).
  private var lastActivity: NSUserActivity?

  internal init() {}

  func register(messenger: FlutterBinaryMessenger) {
    let created = FlutterMethodChannel(name: "limiar/invite_links", binaryMessenger: messenger)
    created.setMethodCallHandler { [weak self] call, result in
      guard let self else { return result(nil) }
      switch call.method {
      case "takeLink":
        result(self.takePending())
      default:
        result(FlutterMethodNotImplemented)
      }
    }
    channel = created
  }

  internal func takePending() -> String? {
    let link = pending
    pending = nil
    return link
  }

  @discardableResult
  func handle(userActivity: NSUserActivity) -> Bool {
    guard userActivity.activityType == NSUserActivityTypeBrowsingWeb,
      let url = userActivity.webpageURL,
      let link = acceptInviteLink(url.absoluteString)
    else {
      return false
    }
    if lastActivity === userActivity {
      return true
    }
    lastActivity = userActivity
    pending = link
    channel?.invokeMethod("received", arguments: nil)
    return true
  }
}
