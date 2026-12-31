import Flutter
import Foundation

/// Canal `limiar/invite_links` (S1-T9b): recebe Universal Links na abertura e em segundo plano e
/// guarda apenas o último link válido (com prazo monotônico de 10 min) até o Dart buscá-lo com
/// `takeLink`. O código nunca vai para log.
final class InviteLinkChannel {
  static let shared = InviteLinkChannel()
  static let ttlSeconds: TimeInterval = 10 * 60

  private let now: () -> TimeInterval
  private var channel: FlutterMethodChannel?
  private var pending: String?
  private var pendingAt: TimeInterval?
  /// Guarda referência ao próprio objeto para evitar colisão de endereço liberado (SEC-S1-135).
  private var lastActivity: NSUserActivity?

  internal init(now: @escaping () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }) {
    self.now = now
  }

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
    let receivedAt = pendingAt
    pending = nil
    pendingAt = nil
    guard let link, let receivedAt else { return nil }
    // Relógio monotônico: vencido em >= 10 min ou diferença negativa (SEC-S1-143).
    let elapsed = now() - receivedAt
    guard elapsed >= 0, elapsed < Self.ttlSeconds else { return nil }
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
    pendingAt = now()
    channel?.invokeMethod("received", arguments: nil)
    return true
  }
}
