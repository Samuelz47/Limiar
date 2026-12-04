using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Limiar.Engine.Tests.Projection;

/// <summary>
/// Serialização canônica por <b>tipo em runtime</b>, recursiva, de toda propriedade pública.
/// Diferente do System.Text.Json (que serializa pelo tipo declarado e esconderia campos de
/// subclasses de <c>SeatCard</c>), aqui qualquer campo novo que alguém adicionar às views entra
/// automaticamente na comparação de não-interferência.
/// </summary>
internal static class ViewDump
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Props = new();

    public static string Of(object? value)
    {
        var sb = new StringBuilder();
        Write(sb, value, depth: 0);
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, object? value, int depth)
    {
        if (depth > 32)
            throw new InvalidOperationException("Grafo profundo demais (ciclo?).");
        switch (value)
        {
            case null:
                sb.Append("null");
                return;
            case string s:
                sb.Append('"').Append(s).Append('"');
                return;
            case Enum e:
                sb.Append(e.GetType().Name).Append('.').Append(e);
                return;
            case Guid or bool or char or decimal:
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
        }

        var type = value.GetType();
        if (type.IsPrimitive)
        {
            sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            return;
        }
        if (value is IEnumerable items)
        {
            sb.Append('[');
            var first = true;
            foreach (var item in items)
            {
                if (!first) sb.Append(',');
                first = false;
                Write(sb, item, depth + 1);
            }
            sb.Append(']');
            return;
        }

        sb.Append(type.Name).Append('{');
        var props = Props.GetOrAdd(type, t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToArray());
        var firstProp = true;
        foreach (var p in props)
        {
            if (!firstProp) sb.Append(',');
            firstProp = false;
            sb.Append(p.Name).Append('=');
            Write(sb, p.GetValue(value), depth + 1);
        }
        sb.Append('}');
    }
}
