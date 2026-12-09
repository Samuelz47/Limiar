/// Contrato do servidor em Dart (docs/03 §3). Importe só este arquivo.
///
/// `contracts.g.dart` é gerado por `tools/gen_contracts.sh` a partir dos JSON Schemas de
/// `backend/src/Limiar.Contracts/schemas/`. O cliente só lê estes tipos e monta comandos:
/// nenhum cálculo de jogo mora aqui (`AGENTS.md` §4, regra 1).
library;

export 'contracts.g.dart';
export 'json_util.dart' show ContractFormatException;
export 'protocol.dart';
