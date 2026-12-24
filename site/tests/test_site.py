"""python3 -m unittest discover -s site/tests"""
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
        termos = build.gerar()["termos/index.html"].decode()
        self.assertIn("Vale a lei brasileira.", termos)
        self.assertNotIn("Nunca escrever CPF", termos)  # comentário do documento


class Publicacao(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.saida = Path(self.tmp.name) / "v1"

    def test_preenchido_passa(self):
        preencher.preencher(dict(FALSOS), self.saida)
        self.assertEqual([], verificar.verificar(self.saida))
        self.assertIn("1 &amp; 2", (self.saida / "termos/index.html").read_text(encoding="utf-8"))

    def test_recusas(self):
        preencher.preencher(dict(FALSOS), self.saida)
        faq = self.saida / "faq/index.html"
        original = faq.read_text(encoding="utf-8")
        for ruim in ("[PO]", "{{OUTRO}}", '<a href="/nao-existe/">x</a>', '<a href="/faq/#nada">x</a>',
                     '<img src="https://exemplo.com/x.png" alt="x">', "<script></script>"):
            faq.write_text(original.replace("</main>", ruim + "</main>"), encoding="utf-8")
            self.assertTrue(verificar.verificar(self.saida), ruim)

    def test_valores_ruins_nao_criam_a_pasta(self):
        for chave, ruim in (("ID_DO_EDITOR_ADMOB", "pub-3940256099942544"),
                            ("ID_DO_EDITOR_ADMOB", "123"), ("ENDERECO_DO_VENDEDOR", "[PO]"),
                            ("DOCUMENTO_DO_VENDEDOR", "")):
            with self.assertRaises(build.Erro):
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
