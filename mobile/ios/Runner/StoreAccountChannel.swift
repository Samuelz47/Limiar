import Flutter
import GameKit
import UIKit

/// Canal `tech.mastsoft.limiar/store_account` (docs/05 §4.8.5, D-209).
///
/// Só a prova do 03 §3.8.2 sai daqui, e só com o jogador autenticado e `scopedIDsArePersistent()`
/// (sem isso o id é temporário). Nada do jogador (nome, foto) é lido, e nada é registrado.
final class StoreAccountChannel {
  private static let name = "tech.mastsoft.limiar/store_account"

  private let channel: FlutterMethodChannel
  /// Pedidos que chegaram antes de o Game Center responder.
  private var waiting: [FlutterResult] = []
  private var answered = false
  private var started = false

  init(messenger: FlutterBinaryMessenger) {
    channel = FlutterMethodChannel(name: StoreAccountChannel.name, binaryMessenger: messenger)
    channel.setMethodCallHandler { [weak self] call, result in
      guard let self else { return result(nil) }
      self.authenticate()
      self.handle(call, result: result)
    }
  }

  /// Entrada automática, só a partir da 1ª chamada do canal: ela vem depois da checagem de idade, e a
  /// tela do Game Center não cai em cima da de idade (docs/05 §4.9.4). O sistema chama o bloco com a
  /// resposta e a cada mudança.
  private func authenticate() {
    guard !started else { return }
    started = true
    GKLocalPlayer.local.authenticateHandler = { [weak self] viewController, _ in
      guard let self else { return }
      if let viewController {
        // a tela de entrada é do sistema; a resposta vem numa chamada seguinte
        self.present(viewController)
        return
      }
      self.answered = true
      let waiting = self.waiting
      self.waiting = []
      waiting.forEach { $0(self.entry) }
    }
  }

  private var entry: String {
    GKLocalPlayer.local.isAuthenticated ? "signedIn" : "declined"
  }

  private func handle(_ call: FlutterMethodCall, result: @escaping FlutterResult) {
    switch call.method {
    case "signedIn", "signIn":
      // o iOS não deixa o app pedir a entrada de novo: quem recusou entra pelos Ajustes
      if answered || GKLocalPlayer.local.isAuthenticated {
        result(entry)
      } else {
        waiting.append(result)
      }
    case "proof":
      proof(result)
    default:
      result(FlutterMethodNotImplemented)
    }
  }

  private func proof(_ result: @escaping FlutterResult) {
    let player = GKLocalPlayer.local
    guard player.isAuthenticated, player.scopedIDsArePersistent() else { return result(nil) }
    let teamPlayerId = player.teamPlayerID
    player.fetchItems(forIdentityVerificationSignature: { url, signature, salt, timestamp, error in
      DispatchQueue.main.async {
        guard error == nil, let url, let signature, let salt else { return result(nil) }
        result([
          "teamPlayerId": teamPlayerId,
          "publicKeyUrl": url.absoluteString,
          "signature": signature.base64EncodedString(),
          "salt": salt.base64EncodedString(),
          "timestamp": NSNumber(value: timestamp),
        ])
      }
    })
  }

  private func present(_ viewController: UIViewController) {
    let window = UIApplication.shared.connectedScenes
      .compactMap { $0 as? UIWindowScene }
      .flatMap { $0.windows }
      .first { $0.isKeyWindow }
    window?.rootViewController?.present(viewController, animated: true)
  }
}
