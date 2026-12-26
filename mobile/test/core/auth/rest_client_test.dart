import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';

/// `IoRestClient` contra um servidor HTTP de verdade em loopback.
void main() {
  late HttpServer server;
  late IoRestClient client;
  late Future<void> Function(HttpRequest) handler;
  final seen = <Map<String, Object?>>[];

  setUp(() async {
    seen.clear();
    server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    server.listen((req) async {
      final body = await utf8.decoder.bind(req).join();
      seen.add(<String, Object?>{
        'method': req.method,
        'path': req.uri.path,
        'auth': req.headers.value(HttpHeaders.authorizationHeader),
        'type': req.headers.contentType?.mimeType,
        'body': body,
      });
      await handler(req);
    });
    client = IoRestClient(
      baseUrl: Uri.parse('http://127.0.0.1:${server.port}'),
      timeout: const Duration(seconds: 2),
    );
  });

  tearDown(() => server.close(force: true));

  test('POST com corpo JSON e Bearer; lê o JSON de volta', () async {
    handler = (req) async {
      req.response
        ..statusCode = 200
        ..headers.contentType = ContentType.json
        ..write('{"ok":true}');
      await req.response.close();
    };
    final res = await client.send(
      const RestRequest(
        'POST',
        '/api/auth/refresh',
        body: <String, String>{'refreshToken': 'r'},
        bearer: 'jwt-x',
      ),
    );
    expect(res.status, 200);
    expect(res.ok, isTrue);
    expect(res.json, <String, Object>{'ok': true});
    expect(seen.single['method'], 'POST');
    expect(seen.single['path'], '/api/auth/refresh');
    expect(seen.single['auth'], 'Bearer jwt-x');
    expect(seen.single['type'], 'application/json');
    expect(jsonDecode(seen.single['body']! as String), <String, String>{
      'refreshToken': 'r',
    });
  });

  test('base com barra final e erro do servidor com error.code', () async {
    handler = (req) async {
      req.response
        ..statusCode = 401
        ..headers.contentType = ContentType.json
        ..write(
          '{"error":{"code":"INVALID_REFRESH","message":"Sessão expirada."}}',
        );
      await req.response.close();
    };
    final withSlash = IoRestClient(
      baseUrl: Uri.parse('http://127.0.0.1:${server.port}/'),
    );
    final res = await withSlash.send(const RestRequest('GET', '/api/me'));
    expect(res.status, 401);
    expect(res.ok, isFalse);
    expect(res.errorCode, 'INVALID_REFRESH');
    expect(seen.single['path'], '/api/me');
    expect(seen.single['auth'], isNull);
  });

  test('corpo que não é JSON vira json null', () async {
    handler = (req) async {
      req.response
        ..statusCode = 502
        ..write('<html>bad gateway</html>');
      await req.response.close();
    };
    final res = await client.send(const RestRequest('GET', '/x'));
    expect(res.status, 502);
    expect(res.json, isNull);
    expect(res.errorCode, isNull);
  });

  test(
    'servidor que não responde dentro do prazo → RestNetworkException(timeout)',
    () async {
      final stuck = Completer<void>();
      handler = (req) => stuck.future;
      final fast = IoRestClient(
        baseUrl: Uri.parse('http://127.0.0.1:${server.port}'),
        timeout: const Duration(milliseconds: 200),
      );
      await expectLater(
        fast.send(const RestRequest('GET', '/x')),
        throwsA(
          isA<RestNetworkException>().having(
            (e) => e.reason,
            'reason',
            'timeout',
          ),
        ),
      );
      stuck.complete();
    },
  );

  test('porta fechada → RestNetworkException', () async {
    final port = server.port;
    await server.close(force: true);
    final dead = IoRestClient(
      baseUrl: Uri.parse('http://127.0.0.1:$port'),
      timeout: const Duration(seconds: 2),
    );
    await expectLater(
      dead.send(const RestRequest('GET', '/x')),
      throwsA(isA<RestNetworkException>()),
    );
    // o tearDown fecha de novo: close é idempotente
  });

  test('conexão cortada no meio da resposta → RestNetworkException', () async {
    handler = (req) async {
      final socket = await req.response.detachSocket(writeHeaders: false);
      socket.add(
        utf8.encode('HTTP/1.1 200 OK\r\ncontent-length: 50\r\n\r\n{"a"'),
      );
      await socket.flush();
      socket.destroy();
    };
    await expectLater(
      client.send(const RestRequest('GET', '/x')),
      throwsA(isA<RestNetworkException>()),
    );
  });
}
