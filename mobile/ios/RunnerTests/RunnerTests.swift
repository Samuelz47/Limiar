import Testing

@testable import Runner

struct RunnerTests {

  /// MOB-08 (iOS): a tabela do docs/05 §4.9.3. A mesma lista está em `AgeSignalRuleTest.kt`.
  /// Roda no `ci-ios`, no simulador; a saída para o docs/04 A6 é o log dessa execução.
  @Test func ageSignalTable() {
    let table: [(lower: Int?, upper: Int?, expected: String)] = [
      // Google
      (18, nil, "adult"),
      (16, 17, "minor"),
      (nil, nil, "none"),
      (15, nil, "none"),
      // Apple
      (nil, 12, "minor"),
      (13, 15, "minor"),
      (nil, 18, "minor"),
      // bordas
      (19, nil, "adult"),
      (18, 18, "adult"),
      (17, nil, "none"),
      (17, 18, "minor"),
      (nil, 19, "none"),
      (16, 20, "none"),
    ]
    for row in table {
      #expect(
        ageSignal(lower: row.lower, upper: row.upper) == row.expected,
        "inferior \(String(describing: row.lower)), superior \(String(describing: row.upper))"
      )
    }
  }

  /// S1-T9b (iOS): filtro nativo de Universal Links.
  @Test func inviteLinkRule() {
    let code = "K7Q2M9XR4T"
    for valid in [
      "https://limiar.mastsoft.tech/amigo#\(code)",
      "https://limiar.mastsoft.tech/amigo/#\(code)",
      "https://limiar.mastsoft.tech/sala#\(code)",
      "https://limiar.mastsoft.tech/sala/#\(code)",
    ] {
      #expect(acceptInviteLink(valid) == valid, "devia aceitar \(valid)")
    }
    for invalid: String? in [
      nil,
      "",
      "limiar://amigo#\(code)",
      "limiar://sala#\(code)",
      "http://limiar.mastsoft.tech/amigo#\(code)",
      "https://outro.example/amigo#\(code)",
      "https://limiar.mastsoft.tech.evil.test/amigo#\(code)",
      "https://other@limiar.mastsoft.tech/amigo#\(code)",
      "https://limiar.mastsoft.tech:443/amigo#\(code)",
      "https://limiar.mastsoft.tech/amigo?x=1#\(code)",
      "https://limiar.mastsoft.tech/amigo/?#\(code)",
      "https://limiar.mastsoft.tech/amigo//#\(code)",
      "https://limiar.mastsoft.tech/amigo/extra#\(code)",
      "https://limiar.mastsoft.tech/termos#\(code)",
      "https://limiar.mastsoft.tech/amigo",
      "https://limiar.mastsoft.tech/amigo#",
      "https://limiar.mastsoft.tech/sala/",
      "https://limiar.mastsoft.tech/%61migo#\(code)",
      "https://limiar.mastsoft.tech/amigo#\(code.lowercased())",
      "https://limiar.mastsoft.tech/amigo#I7Q2M9XR4T",
      "https://limiar.mastsoft.tech/amigo#K7Q2M9XR4U",
      "https://limiar.mastsoft.tech/amigo#\(code)A",
      "https://limiar.mastsoft.tech/amigo#\(code)\n",
      " https://limiar.mastsoft.tech/amigo#\(code)",
    ] {
      #expect(acceptInviteLink(invalid) == nil, "devia rejeitar \(String(describing: invalid))")
    }
  }

  /// SEC-S1-135: deduplica a mesma instância de NSUserActivity sem reusar endereço liberado.
  @Test func inviteLinkChannelActivityIdentity() {
    let channel = InviteLinkChannel()
    let url = URL(string: "https://limiar.mastsoft.tech/amigo#K7Q2M9XR4T")!

    let first = NSUserActivity(activityType: NSUserActivityTypeBrowsingWeb)
    first.webpageURL = url
    #expect(channel.handle(userActivity: first))
    #expect(channel.takePending() == url.absoluteString)
    // Mesmo objeto entregue outra vez (ex.: SceneDelegate + AppDelegate): não re-enfileira.
    #expect(channel.handle(userActivity: first))
    #expect(channel.takePending() == nil)

    // Nova instância (novo toque do usuário no mesmo link): deve ser aceita.
    let second = NSUserActivity(activityType: NSUserActivityTypeBrowsingWeb)
    second.webpageURL = url
    #expect(channel.handle(userActivity: second))
    #expect(channel.takePending() == url.absoluteString)

    // Atividade inválida não sobrescreve link válido pendente.
    let third = NSUserActivity(activityType: NSUserActivityTypeBrowsingWeb)
    third.webpageURL = URL(string: "https://limiar.mastsoft.tech/sala#B8R3N0YS5V")!
    #expect(channel.handle(userActivity: third))
    let bad = NSUserActivity(activityType: NSUserActivityTypeBrowsingWeb)
    bad.webpageURL = URL(string: "https://evil.example/amigo#K7Q2M9XR4T")!
    #expect(!channel.handle(userActivity: bad))
    #expect(channel.takePending() == "https://limiar.mastsoft.tech/sala#B8R3N0YS5V")
  }

  /// SEC-S1-143: link parado no canal iOS vence em 10 min e rejeita diferença negativa.
  @Test func inviteLinkChannelMonotonicExpiry() {
    var clock: TimeInterval = 1_000
    let channel = InviteLinkChannel(now: { clock })
    let url = URL(string: "https://limiar.mastsoft.tech/amigo#K7Q2M9XR4T")!

    let a = NSUserActivity(activityType: NSUserActivityTypeBrowsingWeb)
    a.webpageURL = url
    #expect(channel.handle(userActivity: a))
    clock += InviteLinkChannel.ttlSeconds - 1
    #expect(channel.takePending() == url.absoluteString)

    let b = NSUserActivity(activityType: NSUserActivityTypeBrowsingWeb)
    b.webpageURL = url
    #expect(channel.handle(userActivity: b))
    clock += InviteLinkChannel.ttlSeconds
    #expect(channel.takePending() == nil)

    let c = NSUserActivity(activityType: NSUserActivityTypeBrowsingWeb)
    c.webpageURL = url
    #expect(channel.handle(userActivity: c))
    clock -= 1
    #expect(channel.takePending() == nil)
  }

}
