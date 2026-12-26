using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Purchases;

public enum StoreVerdict
{
    Found,
    /// <summary>A loja não reconhece, ou é de outro app. Nunca autoriza o app a finalizar ou consumir.</summary>
    Invalid,
    /// <summary>Sem resposta, ou recusa da <b>nossa</b> credencial: nada muda e quem chamou repete.</summary>
    Unavailable,
}

public sealed record StoreAnswer(StoreVerdict Verdict, StorePurchase? Purchase = null)
{
    public static readonly StoreAnswer Invalid = new(StoreVerdict.Invalid);
    public static readonly StoreAnswer Unavailable = new(StoreVerdict.Unavailable);
    public static StoreAnswer Found(StorePurchase p) => new(StoreVerdict.Found, p);

    /// <summary>Resposta que não dá para creditar, mas que identifica a compra: só serve se ela veio da lista de anuladas, ou para avisar o PO (4802, na Apple).</summary>
    public static StoreAnswer Incomplete(StorePurchase p) => new(StoreVerdict.Unavailable, p);
}

/// <summary>Transações citadas por uma lista da loja; <c>Complete</c> = a janela inteira foi lida.</summary>
public sealed record StoreList(bool Complete, IReadOnlyList<string> Proofs);

/// <summary>
/// Uma loja (03 §3.9.4 e §3.9.5). A <i>prova</i> é o que identifica a transação nela: <c>purchaseToken</c> no Google,
/// <c>transactionId</c> na Apple. Toda resposta vem da loja; nada do app passa daqui.
/// </summary>
public interface IStorePurchaseClient
{
    string Store { get; }

    /// <summary>Formato fechado, conferido antes de qualquer pedido (SEC-R244-03).</summary>
    bool IsProof(string proof);

    /// <summary><paramref name="sandbox"/>: compras de teste liberadas; sem isso, a Apple de teste nem é consultada.</summary>
    Task<StoreAnswer> QueryAsync(string proof, bool sandbox, CancellationToken ct);

    /// <summary>Confirma a entrega na loja. <c>true</c> também quando não há o que fazer (Apple: quem finaliza é o app).</summary>
    Task<bool> ConsumeAsync(string sku, string proof, CancellationToken ct);

    /// <summary>Transações com reembolso (ou reembolso desfeito) desde <paramref name="since"/>.</summary>
    Task<StoreList> ListRefundsAsync(DateTimeOffset since, CancellationToken ct);

    /// <summary>Transações pagas desde <paramref name="since"/>. O Google não tem essa lista: devolve vazia.</summary>
    Task<StoreList> ListPaidAsync(DateTimeOffset since, CancellationToken ct);

    /// <summary>Número da transação a partir do recibo que o jogador tem; <c>null</c> se nada casa ou a loja não responde.</summary>
    Task<IReadOnlyList<string>?> FindReceiptAsync(string receipt, CancellationToken ct);
}

/// <summary>Partes de um pedido às lojas que são iguais nas duas.</summary>
internal static partial class StoreCalls
{
    public const int MaxResponseBytes = 256 * 1024;

    /// <summary>
    /// Qualquer erro ao ler a resposta de uma loja é "sem resposta": o formato real só se prova com ela no ar (P-621), e um valor absurdo
    /// não pode derrubar quem chamou (SEC-R246-01).
    /// </summary>
    public static bool IsBadAnswer(Exception ex) => ex is not OperationCanceledException;

    [GeneratedRegex(@"^[A-Za-z0-9._-]+\z")]
    private static partial Regex SegmentFormat();

    /// <summary>
    /// Pode entrar no caminho de uma URL da loja? Sem <c>/ ? # % :</c>, e nunca <c>.</c> nem <c>..</c>, que o <see cref="Uri"/> resolve
    /// mesmo escapados.
    /// </summary>
    public static bool IsSegment(string value, int maxLength) => value.Length <= maxLength && value is not ("." or "..") && SegmentFormat().IsMatch(value);

    /// <summary>Monta o endereço e confere que o caminho final é o que se quis montar.</summary>
    public static Uri Url(string origin, string path, string query = "")
    {
        var uri = new Uri(origin + path + query);
        return uri.AbsolutePath == path && uri.GetLeftPart(UriPartial.Authority) == origin
            ? uri : throw new InvalidOperationException("O caminho da URL da loja mudou ao ser montado.");
    }

    public static string? Text(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static long? Number(this JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out var n) ? n : null;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : null;
    }

    public static JsonElement Object(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    public static string Jwt(object header, object payload, Func<byte[], byte[]> sign)
    {
        var body = Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(payload));
        return body + "." + Base64UrlEncoder.Encode(sign(Encoding.ASCII.GetBytes(body)));
    }
}
