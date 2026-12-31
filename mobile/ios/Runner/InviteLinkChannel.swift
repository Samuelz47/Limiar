import Flutter
import Foundation

/// Canal `limiar/invite_links` (S1-T9b): recebe Universal Links na abertura e em segundo plano e
/// guarda apenas o último link válido até o Dart buscá-lo com `takeLink`. O código nunca vai para log.
final class InviteLinkChannel {
  static let shared = InviteLinkChannel()

  private var channel: FlutterMethodChannel?
  private var pending: String?
  private var lastActivityId: ObjectIdentifier?

  private init() {}

  func register(messenger: FlutterBinaryMessenger) {
    let created = FlutterMethodChannel(name: "limiar/invite_links", binaryMessenger: messenger)
    created.setMethodCallHandler { [weak self] call, result in
      guard let self else { return result(nil) }
      switch call.method {
      case "takeLink":
        let link = self.pending
        self.pending = nil
        result(link)
      default:
        result(FlutterMethodNotImplemented)
      }
    }
    channel = created
  }

  @discardableResult
  func handle(userActivity: NSUserActivity) -> Bool {
    guard userActivity.activityType == NSUserActivityTypeBrowsingWeb,
      let url = userActivity.webpageURL,
      let link = acceptInviteLink(url.absoluteString)
    else {
      return false
    }
    let activityId = ObjectIdentifier(userActivity)
    if lastActivityId == activityId {
      return true
    }
    lastActivityId = activityId
    pending = link
    channel?.invokeMethod("received", arguments: nil)
    return true
  }
}
