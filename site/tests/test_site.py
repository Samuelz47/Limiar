"""python3 -m unittest discover -s site/tests"""
import json
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import build  # noqa: E402
import preencher  # noqa: E402
import verificar  # noqa: E402

FALSOS = {
    "DOCUMENTO_DO_VENDEDOR": "000.000.000-00",
    "ENDERECO_DO_VENDEDOR": "Rua de Exemplo, 1 & 2, Cidade/UF",
    "ID_DO_EDITOR_ADMOB": "pub-1111111111111111",
}
SHA256_1 = ":".join(["AA"] * 32)
SHA256_2 = ":".join(["BB"] * 32)
TEAM_ID = "ABCDE12345"


class Repositorio(unittest.TestCase):
    def test_public_esta_em_dia(self):
        self.assertEqual([], build.desatualizados(build.gerar(), build.PUBLIC))
        self.assertEqual([], verificar.verificar(build.PUBLIC, publicacao=False))

    def test_pagina_editada_ou_sobrando_e_acusada(self):
        with tempfile.TemporaryDirectory() as d:
            copia = Path(d) / "public"
            shutil.copytree(build.PUBLIC, copia)
            (copia / "faq/index.html").write_text("editada à mão")
            (copia / "extra.html").write_text("sobra")
            self.assertEqual(["extra.html", "faq/index.html"], build.desatualizados(build.gerar(), copia))

    def test_publicar_o_repositorio_cru_e_recusado(self):
        falhas = "\n".join(verificar.verificar(build.PUBLIC))
        for chave in verificar.marcadores():
            self.assertIn(chave, falhas)

    def test_texto_dos_documentos_chega_inteiro(self):
        gerado = build.gerar()
        termos = gerado["termos/index.html"].decode()
        self.assertIn("Vale a lei brasileira.", termos)
        self.assertNotIn("Nunca escrever CPF", termos)  # comentário do documento
        inicio = gerado["index.html"].decode()
        for trecho in ("Conheça o jogo", "Os guardiões", "Ivo", "Cerne", "Náira", "Dólmen", "Minguim", "Vélar",
                       "/assets/tela-mesa.png", "/assets/tela-loja.png", "/assets/tela-recompensas.png"):
            self.assertIn(trecho, inicio)

    def test_paginas_de_convite_amigo_e_sala(self):
        gerado = build.gerar()
        for rota, caminho, esperado in (
            ("amigo/index.html", "/amigo/", ("Convite de amizade", "Amigos", "nunca chega ao nosso servidor")),
            ("sala/index.html", "/sala/", ("Convite para sala privada", "Amigos", "mesmo sem serem amigos")),
        ):
            conteudo = gerado[rota].decode()
            self.assertIn('<meta name="robots" content="noindex">', conteudo)
            self.assertIn(f'<link rel="canonical" href="{build.ENDERECO}{caminho}">', conteudo)
            self.assertIn("#", conteudo)
            self.assertNotIn("<script", conteudo.lower())
            self.assertNotIn("play.google.com", conteudo)
            self.assertNotIn("apps.apple.com", conteudo)
            self.assertNotIn("apelido", conteudo.lower())
            for trecho in esperado:
                self.assertIn(trecho, conteudo)
        # Páginas públicas normais não levam noindex
        for rota in ("index.html", "termos/index.html", "privacidade/index.html", "faq/index.html"):
            self.assertNotIn("noindex", gerado[rota].decode())


class Publicacao(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.saida = Path(self.tmp.name) / "v1"

    def test_preenchido_passa(self):
        preencher.preencher(dict(FALSOS), self.saida)
        self.assertEqual([], verificar.verificar(self.saida))
        self.assertIn("1 &amp; 2", (self.saida / "termos/index.html").read_text(encoding="utf-8"))
        # Sem os marcadores opcionais, os arquivos .well-known não são publicados.
        self.assertFalse((self.saida / ".well-known").exists())

    def test_well_known_com_marcadores_opcionais(self):
        valores = {
            **FALSOS,
            "ANDROID_APP_LINKS_SHA256": f"{SHA256_1},{SHA256_2}",
            "APPLE_TEAM_ID": TEAM_ID,
        }
        preencher.preencher(valores, self.saida)
        self.assertEqual([], verificar.verificar(self.saida))
        assetlinks = json.loads((self.saida / ".well-known/assetlinks.json").read_text(encoding="utf-8"))
        self.assertEqual(assetlinks[0]["target"]["package_name"], "tech.mastsoft.limiar")
        self.assertEqual(assetlinks[0]["target"]["sha256_cert_fingerprints"], [SHA256_1, SHA256_2])
        aasa = json.loads((self.saida / ".well-known/apple-app-site-association").read_text(encoding="utf-8"))
        det = aasa["applinks"]["details"][0]
        self.assertEqual(det["appIDs"], [f"{TEAM_ID}.tech.mastsoft.limiar"])
        self.assertEqual(
            det["components"],
            [{"/": "/amigo"}, {"/": "/amigo/"}, {"/": "/sala"}, {"/": "/sala/"}],
        )

    def test_well_known_so_um_sistema_publica_so_um_arquivo(self):
        preencher.preencher({**FALSOS, "ANDROID_APP_LINKS_SHA256": SHA256_1, "APPLE_TEAM_ID": ""}, self.saida)
        self.assertEqual([], verificar.verificar(self.saida))
        self.assertTrue((self.saida / ".well-known/assetlinks.json").is_file())
        self.assertFalse((self.saida / ".well-known/apple-app-site-association").exists())

    def test_well_known_recusa_formato_ou_caminho_extra(self):
        preencher.preencher({**FALSOS, "ANDROID_APP_LINKS_SHA256": SHA256_1, "APPLE_TEAM_ID": TEAM_ID}, self.saida)
        aasa = self.saida / ".well-known/apple-app-site-association"
        orig_aasa = aasa.read_text(encoding="utf-8")
        for ruim in (
            orig_aasa.replace('"/sala/"', '"/*"'),
            json.dumps({**json.loads(orig_aasa), "webcredentials": {"apps": []}}),
            json.dumps({"applinks": {**json.loads(orig_aasa)["applinks"], "apps": []}}),
            json.dumps({"applinks": {"details": [{**json.loads(orig_aasa)["applinks"]["details"][0], "paths": ["/amigo"]}]}}),
            json.dumps({"applinks": {"details": [{**json.loads(orig_aasa)["applinks"]["details"][0], "components": [{"/": "/amigo"}, {"/": "/amigo/"}, {"/": "/sala"}, {"/": "/sala/"}, {"/": "/extra"}]}]}}),
            "nao-e-json",
        ):
            aasa.write_text(ruim, encoding="utf-8")
            self.assertTrue(verificar.verificar(self.saida), ruim)
        aasa.write_text(orig_aasa, encoding="utf-8")
        self.assertEqual([], verificar.verificar(self.saida))

        al = self.saida / ".well-known/assetlinks.json"
        orig_al = al.read_text(encoding="utf-8")
        base_al = json.loads(orig_al)
        for ruim in (
            orig_al.replace("tech.mastsoft.limiar", "outro.app"),
            json.dumps([{**base_al[0], "extra": 1}]),
            json.dumps([{**base_al[0], "target": {**base_al[0]["target"], "extra": 1}}]),
            "nao-e-json",
        ):
            al.write_text(ruim, encoding="utf-8")
            self.assertTrue(verificar.verificar(self.saida), ruim)
        al.write_text(orig_al, encoding="utf-8")
        self.assertEqual([], verificar.verificar(self.saida))

    def test_recusas(self):
        preencher.preencher(dict(FALSOS), self.saida)
        faq = self.saida / "faq/index.html"
        original = faq.read_text(encoding="utf-8")
        for ruim in ("[PO]", "{{OUTRO}}", '<a href="/nao-existe/">x</a>', '<a href="/faq/#nada">x</a>',
                     '<img src="https://exemplo.com/x.png" alt="x" width="10" height="10">',
                     '<img src="/assets/icone.png" width="10" height="10">',
                     '<img src="/assets/icone.png" alt="x">',
                     '<style>body{}</style>', '<p style="color:red">x</p>', "<script></script>"):
            faq.write_text(original.replace("</main>", ruim + "</main>"), encoding="utf-8")
            self.assertTrue(verificar.verificar(self.saida), ruim)
        # Imagem decorativa com alt="" e dimensões explícitas é válida
        faq.write_text(original.replace("</main>", '<img src="/assets/icone.png" width="16" height="16" alt=""></main>'),
                       encoding="utf-8")
        self.assertEqual([], verificar.verificar(self.saida))
        # Recurso CSS apontando para arquivo inexistente é recusado
        css = self.saida / "assets/site.css"
        css_orig = css.read_text(encoding="utf-8")
        css.write_text(css_orig + '\n.x { background: url("/assets/nao-existe.png"); }\n', encoding="utf-8")
        self.assertTrue(verificar.verificar(self.saida))
        css.write_text(css_orig, encoding="utf-8")

    def test_valores_ruins_nao_criam_a_pasta(self):
        for chave, ruim in (("ID_DO_EDITOR_ADMOB", "pub-3940256099942544"),
                            ("ID_DO_EDITOR_ADMOB", "123"), ("ENDERECO_DO_VENDEDOR", "[PO]"),
                            ("DOCUMENTO_DO_VENDEDOR", ""),
                            ("ANDROID_APP_LINKS_SHA256", "aa:bb"),
                            ("ANDROID_APP_LINKS_SHA256", f"{SHA256_1},{SHA256_1}"),
                            ("APPLE_TEAM_ID", "curto"),
                            ("APPLE_TEAM_ID", "abcde12345"),
                            ("MARCADOR_INEXISTENTE", "x")):
            with self.assertRaises(build.Erro, msg=f"{chave}={ruim}"):
                preencher.preencher({**FALSOS, chave: ruim}, self.saida)
            self.assertFalse(self.saida.exists())
        with self.assertRaises(build.Erro):
            preencher.preencher(dict(FALSOS), build.SITE / "public-preenchido")


class Markdown(unittest.TestCase):
    def test_construcoes_usadas(self):
        saida, _ = build.markdown("## T\n\n**P?**\nR <!-- oculto -->.\n\n- a\n  - b\n\n| x | y |\n|---|---|\n| 1 | 2 |")
        for trecho in ('<h2 id="t">', '<h3 id="p">P?</h3>', "<p>R .</p>", "<ul>\n<li>a\n<ul>", "<td>2</td>"):
            self.assertIn(trecho, saida)

    def test_o_que_nao_entende_e_erro(self):
        for md in ("> citação", "```\nx\n```", "<b>x</b>", "um *itálico*", "[x](outro.md)"):
            with self.assertRaises(build.Erro, msg=md):
                build.markdown(md)


if __name__ == "__main__":
    unittest.main()
