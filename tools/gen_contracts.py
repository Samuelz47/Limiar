#!/usr/bin/env python3
"""Gera os DTOs Dart (mobile/lib/contracts/contracts.g.dart) a partir dos JSON Schemas do servidor.

Fonte: backend/src/Limiar.Contracts/schemas/*.json (gerados pelo Limiar.Contracts.SchemaGen, M2-T2).
Uso: use `tools/gen_contracts.sh` (gera, formata com `dart format` e, com --check, só confere).

Só biblioteca padrão. A saída é determinística (ordem alfabética dos schemas).

O que o schema NAO diz e esta tabela cobre (se o contrato ganhar um tipo novo, o gerador falha
em voz alta em vez de chutar um nome):
  * NESTED_NAMES: nome das classes de objetos aninhados que nao sao `common.*`;
  * ENUM_NAMES: nome do enum para cada conjunto de valores;
  * UNIONS: as unioes `Card` e `Legal` (o schema as perde em `Seat.cards`; o servidor as resolve
    por forma, ver `CardDtoConverter`/`LegalDtoConverter` em Limiar.Contracts/Json.cs);
  * PROP_OVERRIDES: campos cujo tipo o schema nao descreve (`payload` do envelope, `Seat.cards`).
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SCHEMAS = ROOT / "backend/src/Limiar.Contracts/schemas"
OUT = ROOT / "mobile/lib/contracts/contracts.g.dart"

ENUM_NAMES = {
    ("allIn", "bet", "call", "check", "fold", "raise"): "BetAction",
    ("hit", "stay"): "HitDecision",
    ("active", "allIn", "empty", "folded", "sittingOut", "stayed", "waiting"): "SeatStatus",
    ("hit", "reveal", "showdown"): "CardOrigin",
    ("allStayed", "deckEmpty"): "HitPhaseEndReason",
    ("afk", "broke", "left", "sessionReplaced"): "RemovalReason",
}

# Objetos `common.*`: a forma canonica de cada um. Os aninhados com a mesma forma reutilizam a classe.
COMMON_NAMES = {
    "common.Seat": "SeatDto",
    "common.Pot": "PotDto",
    "common.Card.hidden": "HiddenCardDto",
    "common.Card.public": "PublicCardDto",
    "common.Card.own": "OwnCardDto",
    "common.Legal.betting": "BettingLegalDto",
    "common.Legal.hitOrStay": "HitOrStayLegalDto",
}

UNIONS = {
    "CardDto": ["HiddenCardDto", "PublicCardDto", "OwnCardDto"],
    "LegalDto": ["BettingLegalDto", "HitOrStayLegalDto"],
}

# Objetos aninhados (fora de `common.*`) que aparecem 1ª vez neste caminho; os demais sao deduplicados por forma.
NESTED_NAMES = {
    "event.AntesPosted.posted[]": "AntePostedDto",
    "event.BettingRoundEnded.uncalledReturned[]": "UncalledReturnedDto",
    "event.BettingRoundEnded.seats[]": "SeatChipsDto",
    "event.CardsRevealed.private.reveals[]": "RevealDto",
    "event.PotsAwarded.pots[]": "PotAwardDto",
    "event.PotsAwarded.pots[].winners[]": "PotWinnerDto",
    "event.PotsAwarded.stacks[]": "StackDto",
    "event.PotsAwarded.results[]": "HandResultDto",
    "event.ShowdownRevealed.hands[]": "ShowdownHandDto",
    "event.TableSnapshot.private.turn": "TurnDto",
    "event.TableSnapshot.private.reveal": "RevealWindowDto",
    "event.TableSnapshot.private.reveal.yourChoice": "RevealChoiceDto",
    "event.TableSnapshot.private.ending": "HandEndingDto",
    "envelope.CommandAck.error": "ErrorDto",
    "envelope.SyncClockAck.payload": "SyncClockResult",
}

# Evento "publico" cuja variante `.private` e um superconjunto: so a `.private` vira classe.
# O gerador confere o superconjunto (assert) para o dia em que alguem mudar um dos dois.
PRIVATE_SUPERSETS = ("event.CardsRevealed", "event.TurnStarted")

# (classe, campo) -> tipo Dart, expressao de leitura (`v` = valor cru) e de escrita (`v` = valor tipado).
PROP_OVERRIDES = {
    ("EventEnvelope", "payload"): {
        "type": "ServerEventPayload",
        "nullable": False,
        "from": "decodeEventPayload(asString(json['type']), json['payload'])",
        "to": lambda x: f"{x}.toJson()",
    },
    ("ResyncAck", "payload"): {
        "type": "EventEnvelope",
        "nullable": True,
        "conv": "(v) => EventEnvelope.fromJson(asMap(v))",
        "to": lambda x: f"{x}.toJson()",
    },
    ("SeatDto", "cards"): {
        "type": "List<CardDto>",
        "nullable": True,
        "conv": "asList((v) => CardDto.fromJson(asMap(v)))",
        "to": lambda x: f"[for (final c in {x}) c.toJson()]",
    },
}

# `faceUp` esta na base das 3 cartas (CardDtoBase): vai sempre no fio, mesmo que o schema o marque opcional.
FACE_UP_DEFAULT = {"HiddenCardDto": "false", "PublicCardDto": "true", "OwnCardDto": "false"}


def IDENT(x: str) -> str:
    return x


def TO_JSON(x: str) -> str:
    return f"{x}.toJson()"


class GenError(Exception):
    pass


def pascal(s: str) -> str:
    return s[0].upper() + s[1:]


def type_list(schema: dict) -> list:
    t = schema.get("type")
    return t if isinstance(t, list) else [t]


def enum_values(schema: dict) -> tuple[list[str], bool]:
    vals = schema["enum"]
    return [v for v in vals if v is not None], None in vals


def signature(schema) -> object:
    """Forma estrutural de um (sub)schema; usada para reaproveitar classes."""
    if isinstance(schema, bool):
        return ("any",)
    if "oneOf" in schema:
        return ("oneOf", tuple(signature(s) for s in schema["oneOf"]))
    if "enum" in schema:
        vals, nullable = enum_values(schema)
        return ("enum", tuple(sorted(vals)), nullable)
    ts = type_list(schema)
    nullable = "null" in ts
    base = [t for t in ts if t != "null"][0]
    if base == "object" and "properties" in schema:
        req = set(schema.get("required", []))
        props = tuple(sorted((k, k in req, signature(v)) for k, v in schema["properties"].items()))
        return ("object", props, nullable)
    if base == "array":
        return ("array", signature(schema["items"]) if "items" in schema else None, nullable)
    return (base, schema.get("format"), nullable)


class Generator:
    def __init__(self) -> None:
        self.schemas = {p.stem: json.loads(p.read_text(encoding="utf-8")) for p in sorted(SCHEMAS.glob("*.json"))}
        self.classes: dict[str, dict] = {}  # nome -> {fields, doc}
        self.by_sig: dict[object, str] = {}
        self.enums: dict[str, list[str]] = {}
        self.event_payloads: dict[str, str] = {}  # type -> classe
        self.current_root = ""

    # ---- tipos ---------------------------------------------------------------------------------
    def enum_name(self, schema: dict, where: str) -> tuple[str, bool]:
        vals, nullable = enum_values(schema)
        key = tuple(sorted(vals))
        if key not in ENUM_NAMES:
            raise GenError(f"enum sem nome em ENUM_NAMES ({where}): {key}")
        self.enums[ENUM_NAMES[key]] = list(vals)
        return ENUM_NAMES[key], nullable

    def field_type(self, cls: str, prop: str, schema, path: str, required: bool) -> dict:
        """Devolve {dart, nullable, conv, to}: conv = funcao de leitura (v cru -> tipo), to = expressao de escrita."""
        ov = PROP_OVERRIDES.get((cls, prop))
        if ov is not None:
            return {
                "dart": ov["type"],
                "nullable": ov["nullable"] or not required,
                "conv": ov.get("conv"),
                "from": ov.get("from"),
                "to": ov["to"],
            }
        if isinstance(schema, bool):
            return {"dart": "Object?", "nullable": True, "conv": "(v) => v", "to": IDENT}
        if "oneOf" in schema:
            for uname, variants in UNIONS.items():
                if signature(schema) == ("oneOf", tuple(self.by_sig_of(v) for v in variants)):
                    return {
                        "dart": uname,
                        # o schema nao ve o `null` (o conversor do servidor o aceita): `legal: null` vale
                        "nullable": True,
                        "conv": f"(v) => {uname}.fromJson(asMap(v))",
                        "to": TO_JSON,
                    }
            raise GenError(f"oneOf desconhecido em {path}")
        if "enum" in schema:
            name, nullable = self.enum_name(schema, path)
            return {"dart": name, "nullable": nullable or not required, "conv": f"{name}.fromWire", "to": lambda x: f"{x}.wire"}
        ts = type_list(schema)
        nullable = "null" in ts or not required
        base = [t for t in ts if t != "null"][0]
        if base == "integer":
            return {"dart": "int", "nullable": nullable, "conv": "asInt", "to": IDENT}
        if base == "number":
            return {"dart": "double", "nullable": nullable, "conv": "asDouble", "to": IDENT}
        if base == "boolean":
            return {"dart": "bool", "nullable": nullable, "conv": "asBool", "to": IDENT}
        if base == "string":
            return {"dart": "String", "nullable": nullable, "conv": "asString", "to": IDENT}
        if base == "array":
            if "items" not in schema:
                raise GenError(f"array sem items em {path}: acrescente em PROP_OVERRIDES")
            inner = self.field_type(cls, prop + "[]", schema["items"], path + "[]", True)
            inner_to = inner["to"]
            to = IDENT if inner_to is IDENT else (lambda x, f=inner_to: f"[for (final e in {x}) {f('e')}]")
            return {
                "dart": f"List<{inner['dart']}>",
                "nullable": nullable,
                "conv": f"asList({inner['conv']})",
                "to": to,
            }
        if base == "object":
            name = self.object_class(schema, path)
            return {
                "dart": name,
                "nullable": nullable,
                "conv": f"(v) => {name}.fromJson(asMap(v))",
                "to": TO_JSON,
            }
        raise GenError(f"tipo nao suportado em {path}: {schema}")

    def by_sig_of(self, class_name: str) -> object:
        for sig, name in self.by_sig.items():
            if name == class_name:
                return sig
        raise GenError(f"classe {class_name} ainda nao registrada")

    def object_class(self, schema: dict, path: str) -> str:
        sig = signature(schema)
        # a nulabilidade do objeto nao muda a classe
        sig = (sig[0], sig[1], False)
        if sig in self.by_sig:
            return self.by_sig[sig]
        if path not in NESTED_NAMES:
            raise GenError(
                f"objeto aninhado sem nome em {path}: acrescente em NESTED_NAMES (ou o contrato ganhou um tipo novo)"
            )
        name = NESTED_NAMES[path]
        self.by_sig[sig] = name
        self.add_class(name, schema, path)
        return name

    # ---- classes -------------------------------------------------------------------------------
    def add_class(self, name: str, schema: dict, path: str, doc: str = "") -> None:
        required = set(schema.get("required", []))
        fields = []
        for prop, sub in schema.get("properties", {}).items():
            if prop == "faceUp" and name in FACE_UP_DEFAULT:
                fields.append({"name": prop, "face_up": True, "default": FACE_UP_DEFAULT[name]})
                continue
            ft = self.field_type(name, prop, sub, f"{path}.{prop}", prop in required)
            fields.append({"name": prop, "required": prop in required, **ft})
        self.classes[name] = {"fields": fields, "doc": doc, "schema": path}

    def build(self) -> None:
        # 1) comuns: definem as classes canonicas (e as variantes das uniões)
        for stem, cname in COMMON_NAMES.items():
            schema = self.schemas[stem]
            sig = signature(schema)
            self.by_sig[(sig[0], sig[1], False)] = cname
        for stem, cname in COMMON_NAMES.items():
            self.add_class(cname, self.schemas[stem], stem)
        # 2) comandos, envelopes e eventos
        for stem in sorted(self.schemas):
            if stem.startswith("common."):
                continue
            schema = self.schemas[stem]
            if stem.startswith("command."):
                name = stem.split(".", 1)[1] + "Command"
            elif stem.startswith("envelope."):
                name = stem.split(".", 1)[1]
            else:
                ev = stem.split(".", 1)[1]
                is_private = ev.endswith(".private")
                ev = ev.removesuffix(".private")
                base = f"event.{ev}"
                if not is_private and f"{base}.private" in self.schemas:
                    if base not in PRIVATE_SUPERSETS:
                        raise GenError(f"{base} tem variante .private e nao esta em PRIVATE_SUPERSETS")
                    self.assert_subset(schema, self.schemas[f"{base}.private"], base)
                    continue
                name = ev + "Payload"
                self.event_payloads[ev] = name
            sig = signature(schema)
            if (sig[0], sig[1], False) in self.by_sig and stem.startswith("envelope.") is False:
                # payload de evento com a mesma forma de um objeto ja existente: continua sendo classe propria
                pass
            self.add_class(name, schema, stem)
        # as classes de payload/envelope nao entram em by_sig (nao sao reaproveitadas como aninhadas)

    def assert_subset(self, pub: dict, priv: dict, where: str) -> None:
        """Toda propriedade publica existe na privada com o mesmo tipo; as extras da privada sao opcionais."""
        if "properties" in pub:
            for k, v in pub["properties"].items():
                if k not in priv.get("properties", {}):
                    raise GenError(f"{where}: `{k}` publico nao existe na variante privada")
                self.assert_subset(v, priv["properties"][k], f"{where}.{k}")
            extra = set(priv["properties"]) - set(pub["properties"])
            if extra & set(priv.get("required", [])):
                raise GenError(f"{where}: campo privado obrigatorio {extra & set(priv['required'])}")
        if "items" in pub:
            self.assert_subset(pub["items"], priv["items"], where + "[]")

    # ---- saida ---------------------------------------------------------------------------------
    def emit(self) -> str:
        out: list[str] = []
        w = out.append
        w("// GERADO por tools/gen_contracts.sh a partir de backend/src/Limiar.Contracts/schemas/*.json.")
        w("// NAO EDITE: mude o contrato (docs/03 + C#), regenere os schemas e rode o script.")
        w("//")
        w("// ignore_for_file: require_trailing_commas")
        w("")
        w("import 'json_util.dart';")
        w("")

        for ename in sorted(self.enums):
            vals = self.enums[ename]
            w(f"/// Valores de `{ename}` no fio (camelCase).")
            w(f"enum {ename} {{")
            w(",\n".join(f"  {v}('{v}')" for v in sorted(vals)) + ";")
            w("")
            w(f"  const {ename}(this.wire);")
            w("")
            w("  final String wire;")
            w("")
            w(f"  static {ename} fromWire(Object? value) {{")
            w(f"    for (final v in {ename}.values) {{")
            w("      if (v.wire == value) return v;")
            w("    }")
            w(f"    throw ContractFormatException('{ename} desconhecido: $value');")
            w("  }")
            w("}")
            w("")

        # uniões
        w("/// Ponto de partida de todo payload de evento do servidor (`EventEnvelope.payload`).")
        w("sealed class ServerEventPayload {")
        w("  const ServerEventPayload();")
        w("")
        w("  Map<String, dynamic> toJson();")
        w("}")
        w("")
        w("/// `type` que este cliente nao conhece (servidor mais novo). O estado nao o aplica.")
        w("final class UnknownEventPayload extends ServerEventPayload {")
        w("  const UnknownEventPayload(this.type, this.raw);")
        w("")
        w("  final String type;")
        w("  final Object? raw;")
        w("")
        w("  @override")
        w("  Map<String, dynamic> toJson() =>")
        w("      raw is Map<String, dynamic> ? raw as Map<String, dynamic> : <String, dynamic>{};")
        w("")
        w("  @override")
        w("  bool operator ==(Object other) =>")
        w("      identical(this, other) ||")
        w("      other is UnknownEventPayload && other.type == type && deepEquals(other.raw, raw);")
        w("")
        w("  @override")
        w("  int get hashCode => Object.hash(type, deepHash(raw));")
        w("}")
        w("")

        w("/// União de cartas por forma (docs/03 §3.5): `slot` → própria; `faceUp: true` → aberta;")
        w("/// com `value` → própria fechada; senão fechada alheia. Mesma regra do `CardDtoConverter` do servidor.")
        w("sealed class CardDto {")
        w("  const CardDto();")
        w("")
        w("  bool get faceUp;")
        w("")
        w("  factory CardDto.fromJson(Map<String, dynamic> json) {")
        w("    if (json.containsKey('slot')) return OwnCardDto.fromJson(json);")
        w("    if (json['faceUp'] == true) return PublicCardDto.fromJson(json);")
        w("    if (json.containsKey('value')) return OwnCardDto.fromJson(json);")
        w("    return HiddenCardDto.fromJson(json);")
        w("  }")
        w("")
        w("  Map<String, dynamic> toJson();")
        w("}")
        w("")
        w("/// União de `legal` (docs/03 §3.5): `canHit` → Puxar/Parar; senão apostas.")
        w("sealed class LegalDto {")
        w("  const LegalDto();")
        w("")
        w("  factory LegalDto.fromJson(Map<String, dynamic> json) =>")
        w("      json.containsKey('canHit') ? HitOrStayLegalDto.fromJson(json) : BettingLegalDto.fromJson(json);")
        w("")
        w("  Map<String, dynamic> toJson();")
        w("}")
        w("")

        union_of = {v: u for u, vs in UNIONS.items() for v in vs}
        for cname in sorted(self.classes):
            self.emit_class(out, cname, self.classes[cname], union_of.get(cname))

        # registro de eventos
        w("/// `type` do envelope → leitor do payload. Gerado dos `event.*.json`.")
        w("const List<String> kEventTypes = <String>[")
        for ev in sorted(self.event_payloads):
            w(f"  '{ev}',")
        w("];")
        w("")
        w("/// Lê o `payload` de um `Event` pelo `type`. Tipo desconhecido vira [UnknownEventPayload].")
        w("ServerEventPayload decodeEventPayload(String type, Object? payload) {")
        w("  switch (type) {")
        for ev in sorted(self.event_payloads):
            w(f"    case '{ev}':")
            w(f"      return {self.event_payloads[ev]}.fromJson(asMap(payload));")
        w("    default:")
        w("      return UnknownEventPayload(type, payload);")
        w("  }")
        w("}")
        return "\n".join(out) + "\n"

    def emit_class(self, out: list[str], cname: str, info: dict, union: str | None) -> None:
        w = out.append
        fields = info["fields"]
        is_payload = cname in self.event_payloads.values()
        w(f"/// Schema `{info['schema']}`.")
        if is_payload:
            w(f"final class {cname} extends ServerEventPayload {{")
        elif union:
            w(f"final class {cname} implements {union} {{")
        else:
            w(f"final class {cname} {{")

        # construtor
        if not fields:
            w(f"  const {cname}();")
        else:
            w(f"  const {cname}({{")
            for f in fields:
                if f.get("face_up"):
                    w(f"    this.faceUp = {f['default']},")
                elif f["required"] and True:
                    w(f"    required this.{f['name']},")
                else:
                    w(f"    this.{f['name']},")
            w("  });")
        w("")

        # fromJson
        const_kw = "const " if not fields else ""
        w(f"  factory {cname}.fromJson(Map<String, dynamic> json) => {const_kw}{cname}(")
        for f in fields:
            n = f["name"]
            if f.get("face_up"):
                w(f"        faceUp: optField(json, 'faceUp', asBool) ?? {f['default']},")
            elif f.get("from"):
                w(f"        {n}: {f['from']},")
            else:
                fn = "reqField" if (f["required"] and not f["nullable"]) else "optField"
                w(f"        {n}: {fn}(json, '{n}', {f['conv']}),")
        w("      );")
        w("")

        # campos
        for f in fields:
            if f.get("face_up"):
                w("  @override")
                w("  final bool faceUp;")
                continue
            t = f["dart"] + ("?" if f["nullable"] else "")
            w(f"  final {t} {f['name']};")
        if fields:
            w("")

        # toJson
        if is_payload or union:
            w("  @override")
        if not fields:
            w("  Map<String, dynamic> toJson() => <String, dynamic>{};")
        else:
            w("  Map<String, dynamic> toJson() => <String, dynamic>{")
            for f in fields:
                n = f["name"]
                if f.get("face_up"):
                    w("        'faceUp': faceUp,")
                    continue
                to = f["to"]
                if not f["nullable"]:
                    w(f"        '{n}': {to(n)},")
                elif f["required"]:
                    # obrigatorio e anulavel: sempre no fio (null quando vazio)
                    expr = n if to is IDENT else f"switch ({n}) {{ final v? => {to('v')}, null => null }}"
                    w(f"        '{n}': {expr},")
                else:
                    w(f"        if ({n} case final v?) '{n}': {to('v')},")
            w("      };")
        w("")

        # ==, hashCode, toString
        w("  @override")
        w("  bool operator ==(Object other) =>")
        w("      identical(this, other) ||")
        if fields:
            conds = " &&\n          ".join(f"deepEquals(other.{f['name']}, {f['name']})" for f in fields)
            w(f"      other is {cname} &&\n          {conds};")
        else:
            w(f"      other is {cname};")
        w("")
        w("  @override")
        if fields:
            hashes = ", ".join(f"deepHash({f['name']})" for f in fields)
            w(f"  int get hashCode => Object.hashAll(<Object?>[{cname}, {hashes}]);")
        else:
            w("  int get hashCode => runtimeType.hashCode;")
        w("")
        w("  @override")
        w(f"  String toString() => '{cname}(${{toJson()}})';")
        w("}")
        w("")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default=str(OUT))
    args = ap.parse_args()
    g = Generator()
    try:
        g.build()
    except GenError as e:
        print(f"gen_contracts: {e}", file=sys.stderr)
        return 1
    text = g.emit()
    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(text, encoding="utf-8", newline="\n")
    print(f"gen_contracts: {len(g.classes)} classes, {len(g.enums)} enums, {len(g.event_payloads)} eventos -> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
