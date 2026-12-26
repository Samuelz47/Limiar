import DeclaredAgeRange
import Flutter
import UIKit

/// Canal `tech.mastsoft.limiar/age_signal` (docs/05 §4.9.4, D-213).
///
/// Só `adult`, `minor` ou `none` sai daqui: os limites de idade e o resto da resposta da Apple ficam
/// neste arquivo, e nada é registrado nem guardado. Qualquer falha, ou iOS abaixo do 26, vale `none`.
final class AgeSignalChannel {
  private static let name = "tech.mastsoft.limiar/age_signal"
  private static let none = "none"

  private let channel: FlutterMethodChannel

  init(messenger: FlutterBinaryMessenger) {
    channel = FlutterMethodChannel(name: AgeSignalChannel.name, binaryMessenger: messenger)
    channel.setMethodCallHandler { call, result in
      switch call.method {
      case "check":
        AgeSignalChannel.check(result)
      default:
        result(FlutterMethodNotImplemented)
      }
    }
  }

  private static func check(_ result: @escaping FlutterResult) {
    guard #available(iOS 26.0, *) else { return result(none) }
    Task { @MainActor in
      result(await request())
    }
  }

  @available(iOS 26.0, *)
  @MainActor
  private static func request() async -> String {
    guard let presenter = topViewController() else { return none }
    do {
      // pode abrir a tela do sistema que pede a autorização
      let response = try await AgeRangeService.shared.requestAgeRange(ageGates: 18, in: presenter)
      guard case let .sharing(range) = response else { return none }
      return ageSignal(lower: range.lowerBound, upper: range.upperBound)
    } catch {
      return none
    }
  }

  @MainActor
  private static func topViewController() -> UIViewController? {
    let windows = UIApplication.shared.connectedScenes
      .compactMap { $0 as? UIWindowScene }
      .flatMap { $0.windows }
    var top = (windows.first { $0.isKeyWindow } ?? windows.first)?.rootViewController
    while let presented = top?.presentedViewController { top = presented }
    return top
  }
}
