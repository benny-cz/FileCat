"""Tests for the website's Markdown renderer: the subset, escaping, and every document the site renders.

    python -I -m unittest discover -s eng/website -p "test_*.py"
"""
from pathlib import Path
import re
import sys
import unittest

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import sitemarkdown as md  # noqa: E402

REPO = HERE.parents[1]


def html(text, **kwargs):
    return md.render(text, **kwargs).html


class Blocks(unittest.TestCase):
    def test_atx_headings_get_github_ids(self):
        doc = md.render("# FileCat 1.1.0\n\n## What's new since 1.0.0\n\n### The terminal UI (filecat-tui) ##\n")
        self.assertEqual(doc.title, "FileCat 1.1.0")
        self.assertEqual(doc.ids, ["filecat-110", "whats-new-since-100", "the-terminal-ui-filecat-tui"])
        self.assertIn('<h3 id="the-terminal-ui-filecat-tui">The terminal UI (filecat-tui)</h3>', doc.html)

    def test_repeated_headings_get_numbered_ids(self):
        doc = md.render("## Windows 10\n\n## Windows 10\n\n## Windows 10-1\n")
        self.assertEqual(doc.ids, ["windows-10", "windows-10-1", "windows-10-1-1"])

    def test_heading_id_uses_plain_text(self):
        doc = md.render("## First start: the `launch` **guard**\n")
        self.assertEqual(doc.ids, ["first-start-the-launch-guard"])
        self.assertIn("<code>launch</code> <strong>guard</strong>", doc.html)

    def test_setext_headings(self):
        doc = md.render("Title\n=====\n\nSub\n---\n")
        self.assertEqual(doc.html, '<h1 id="title">Title</h1>\n<h2 id="sub">Sub</h2>')

    def test_not_headings(self):
        self.assertEqual(html("#hashtag\n"), "<p>#hashtag</p>")
        self.assertEqual(html("\\# not a heading\n"), "<p># not a heading</p>")

    def test_paragraphs_soft_and_hard_breaks(self):
        self.assertEqual(html("one\ntwo  \nthree\\\nfour\n\nfive"),
                         "<p>one\ntwo<br>\nthree<br>\nfour</p>\n<p>five</p>")

    def test_fenced_code_keeps_text_and_escapes(self):
        out = html("```sh\nprintf 'a\\n' | tee <x> &y\n```\n")
        self.assertEqual(out, '<pre><code class="language-sh">printf \'a\\n\' | tee &lt;x&gt; &amp;y\n</code></pre>')
        self.assertEqual(html("~~~\n```\nkept\n~~~\n"), "<pre><code>```\nkept\n</code></pre>")

    def test_unclosed_fence_runs_to_the_end(self):
        self.assertEqual(html("```\na\n\nb"), "<pre><code>a\n\nb\n</code></pre>")

    def test_indented_code(self):
        self.assertEqual(html("para\n\n    code line\n      more\n\nafter"),
                         "<p>para</p>\n<pre><code>code line\n  more\n</code></pre>\n<p>after</p>")

    def test_thematic_breaks(self):
        self.assertEqual(html("a\n\n---\n\n* * *\n\n___\n"), "<p>a</p>\n<hr>\n<hr>\n<hr>")

    def test_block_quote_with_nested_blocks_and_lazy_line(self):
        out = html("> **Note:** one\nlazy\n>\n> - item\n")
        self.assertEqual(out, "<blockquote>\n<p><strong>Note:</strong> one\nlazy</p>\n<ul>\n<li>item</li>\n</ul>\n"
                              "</blockquote>")

    def test_tight_nested_lists(self):
        out = html("- a\n  - b\n  - c\n- d\n")
        self.assertEqual(out, "<ul>\n<li>a\n<ul>\n<li>b</li>\n<li>c</li>\n</ul></li>\n<li>d</li>\n</ul>")

    def test_loose_list_with_code_and_paragraphs(self):
        text = "- **Linux:** once:\n\n  ```sh\n  sudo ./x.sh\n  ```\n\n  It installs.\n- **macOS:** too\n"
        out = html(text)
        self.assertIn("<li><p><strong>Linux:</strong> once:</p>\n<pre><code class=\"language-sh\">sudo ./x.sh\n"
                      "</code></pre>\n<p>It installs.</p></li>", out)
        self.assertIn("<li><p><strong>macOS:</strong> too</p></li>", out)

    def test_nested_list_then_paragraph_in_item(self):
        text = "- keeps:\n  - one;\n  - two.\n\n  Delete them.\n- next\n"
        out = html(text)
        self.assertIn("<li><p>keeps:</p>\n<ul>\n<li>one;</li>\n<li>two.</li>\n</ul>\n<p>Delete them.</p></li>", out)

    def test_ordered_lists(self):
        self.assertEqual(html("1. one\n2. two\n"), "<ol>\n<li>one</li>\n<li>two</li>\n</ol>")
        self.assertEqual(html("3) three\n4) four\n"), '<ol start="3">\n<li>three</li>\n<li>four</li>\n</ol>')
        out = html("1. Put the page:\n   - a\n   - b\n2. Then\n")
        self.assertIn("<li>Put the page:\n<ul>\n<li>a</li>\n<li>b</li>\n</ul></li>", out)

    def test_different_bullets_start_new_lists(self):
        self.assertEqual(html("- a\n+ b\n"), "<ul>\n<li>a</li>\n</ul>\n<ul>\n<li>b</li>\n</ul>")

    def test_paragraph_continuation_inside_item(self):
        self.assertEqual(html("- first line\n  second line\n"), "<ul>\n<li>first line\nsecond line</li>\n</ul>")

    def test_tables(self):
        text = "| Left | Mid | Right |\n|:---|:---:|---:|\n| `a\\|b` | [x](#y) | **z** |\n| short |\n"
        out = html(text)
        self.assertIn('<th class="left">Left</th><th class="center">Mid</th><th class="right">Right</th>', out)
        self.assertIn('<td class="left"><code>a|b</code></td><td class="center"><a href="#y">x</a></td>'
                      '<td class="right"><strong>z</strong></td>', out)
        self.assertIn('<td class="left">short</td><td class="center"></td><td class="right"></td>', out)
        self.assertTrue(out.startswith('<div class="table-wrap">'))

    def test_table_needs_matching_delimiter_row(self):
        self.assertEqual(html("| a | b |\n|---|\n"), "<p>| a | b |\n|---|</p>")

    def test_html_comments_are_dropped(self):
        text = "<!--\nblock comment\n-->\n\nText <!-- WORKER: inline --> here.\n\n**X** <!-- a\nb --> y\n"
        out = html(text)
        self.assertEqual(out, "<p>Text  here.</p>\n<p><strong>X</strong>  y</p>")

    def test_comment_followed_by_text_on_its_last_line(self):
        self.assertEqual(html("<!-- note --> visible\n"), "<p>visible</p>")

    def test_unterminated_comment_is_an_error(self):
        with self.assertRaises(md.MarkdownError):
            md.render("a <!-- never closed\n")
        with self.assertRaises(md.MarkdownError):
            md.render("<!-- never closed\n\nmore\n")

    def test_raw_html_is_shown_as_text(self):
        self.assertEqual(html('<script>alert("x")</script> & <b>b</b>'),
                         "<p>&lt;script&gt;alert(\"x\")&lt;/script&gt; &amp; &lt;b&gt;b&lt;/b&gt;</p>")

    def test_directives(self):
        doc = md.render("a\n\n{{release}}\n\nb {{release}}\n", directives={"release": '<p class="x">R</p>'})
        self.assertEqual(doc.html, '<p>a</p>\n<p class="x">R</p>\n<p>b {{release}}</p>')
        self.assertEqual(doc.directives_used, {"release"})
        with self.assertRaises(md.MarkdownError):
            md.render("{{unknown}}\n")


class Inline(unittest.TestCase):
    def test_emphasis(self):
        cases = {
            "**a**": "<strong>a</strong>",
            "*a*": "<em>a</em>",
            "***a***": "<em><strong>a</strong></em>",
            "**a *b* c**": "<strong>a <em>b</em> c</strong>",
            "*a **b** c*": "<em>a <strong>b</strong> c</em>",
            "__a__ _b_": "<strong>a</strong> <em>b</em>",
            "snake_case_name": "snake_case_name",
            "a * b * c": "a * b * c",
            "**unclosed": "**unclosed",
            "**Tools → Recover**,": "<strong>Tools → Recover</strong>,",
            "x **[l](u)** y": 'x <strong><a href="u">l</a></strong> y',
            "[**b**](u)": '<a href="u"><strong>b</strong></a>',
        }
        for source, expected in cases.items():
            with self.subTest(source=source):
                self.assertEqual(html(source), f"<p>{expected}</p>")

    def test_code_spans(self):
        self.assertEqual(html("`a*b*` *c*"), "<p><code>a*b*</code> <em>c</em></p>")
        self.assertEqual(html("``a ` b``"), "<p><code>a ` b</code></p>")
        self.assertEqual(html("` `` `"), "<p><code>``</code></p>")
        self.assertEqual(html("`<tag> & \\n`"), "<p><code>&lt;tag&gt; &amp; \\n</code></p>")
        self.assertEqual(html("`unclosed"), "<p>`unclosed</p>")

    def test_backslash_escapes(self):
        self.assertEqual(html("\\*not\\* \\[x\\](y) a\\b"), "<p>*not* [x](y) a\\b</p>")

    def test_entities(self):
        self.assertEqual(html("&amp; &copy; &#65; &bogus; AT&T"), "<p>&amp; © A &amp;bogus; AT&amp;T</p>")

    def test_links(self):
        self.assertEqual(html('[a](<x y> "T")'), '<p><a href="x y" title="T">a</a></p>')
        self.assertEqual(html("[a](f(x)) [b]"), '<p><a href="f(x)">a</a> [b]</p>')
        self.assertEqual(html("[a](\"x\")"), '<p><a href="&quot;x&quot;">a</a></p>')
        self.assertEqual(html("[a [b](c) d](e)"), '<p>[a <a href="c">b</a> d](e)</p>')
        self.assertEqual(html("<https://x.example/a?b=1&c=2>"),
                         '<p><a href="https://x.example/a?b=1&amp;c=2">https://x.example/a?b=1&amp;c=2</a></p>')

    def test_unsafe_schemes_become_text(self):
        self.assertEqual(html("[run](javascript:alert(1))"), "<p>run</p>")
        self.assertEqual(html("[data](data:text/html,x)"), "<p>data</p>")

    def test_link_resolver_can_drop_a_link(self):
        out = html("[servicing](docs/SERVICING.md) and [site](/download/)",
                   resolve_link=lambda dest: None if dest.endswith(".md") else dest)
        self.assertEqual(out, '<p>servicing and <a href="/download/">site</a></p>')

    def test_images(self):
        def resolve(src, alt):
            return {"src": "/s/" + src, "width": 10, "height": 20}

        out = html('[![The *alt* "text"](p.png)](p.png)', resolve_image=resolve)
        self.assertEqual(out, '<p><a href="p.png"><img src="/s/p.png" alt="The alt &quot;text&quot;" width="10" '
                              'height="20"></a></p>')
        with self.assertRaises(md.MarkdownError):
            md.render("![x](p.png)")

    def test_pictures_after_the_first_load_lazily(self):
        def resolve(src, alt):
            return {"src": "/s/" + src, "width": 10, "height": 20}

        out = html("![one](a.png)\n\n| x | y |\n|---|---|\n| ![two](b.png) | ![three](c.png) |\n", resolve_image=resolve)
        self.assertIn('<img src="/s/a.png" alt="one" width="10" height="20">', out)
        self.assertIn('<img src="/s/b.png" alt="two" width="10" height="20" loading="lazy">', out)
        self.assertIn('<img src="/s/c.png" alt="three" width="10" height="20" loading="lazy">', out)


class Leaks(unittest.TestCase):
    def test_find_leaks_reports_raw_markdown_outside_code(self):
        self.assertEqual(md.find_leaks("<p>fine <code>**x** | --- | ](</code></p><pre>```</pre>"), [])
        samples = {
            "<p>a **b**</p>": "strong emphasis",
            "<p>[x](y)</p>": "link",
            "<td>|---|</td>": "table",
            "<p>{{x}}</p>": "directive",
            "<p>&lt;!-- c --&gt;</p>": "HTML comment",
            "<p>text\n- item</p>": "list item",
            "<p>text\n# heading</p>": "heading",
            "<p>```sh</p>": "code fence",
        }
        for fragment, kind in samples.items():
            with self.subTest(fragment=fragment):
                found = md.find_leaks(fragment)
                self.assertTrue(any(kind in f for f in found), found)


def site_documents():
    docs = {
        "eng/website/content/home.md": ("release", "contact", "video1", "video2"),
        "eng/website/content/filecat-tui.md": ("video3",),
        "eng/website/content/video1.md": ("video",),
        "eng/website/content/video2.md": ("video",),
        "eng/website/content/video3.md": ("video",),
        "docs/DOWNLOAD.md": (),
        "docs/PRIVACY.md": (),
        "SECURITY.md": (),
    }
    for notes in sorted((REPO / "docs" / "release").glob("*/RELEASE_NOTES_*.md")):
        docs[notes.relative_to(REPO).as_posix()] = ()
    return docs


class SiteDocuments(unittest.TestCase):
    """Every document the website renders: nothing leaks, and every in-page link has its heading."""

    def test_every_site_document_renders_cleanly(self):
        for name, expected_directives in site_documents().items():
            with self.subTest(document=name):
                text = (REPO / name).read_text(encoding="utf-8")
                directives = {directive: f"<p>{directive}</p>" for directive in expected_directives}
                doc = md.render(text, directives=directives,
                                resolve_image=lambda src, alt: {"src": src, "width": 1, "height": 1})
                self.assertEqual(doc.directives_used, set(expected_directives))
                self.assertEqual(md.find_leaks(doc.html), [])
                self.assertTrue(doc.title)
                anchors = re.findall(r'href="#([^"]+)"', doc.html)
                for anchor in anchors:
                    self.assertIn(anchor, doc.ids, f"{name} links #{anchor}, which no heading has")
                for raw in ("**", "|---|", "](", "<!--"):
                    visible = re.sub(r"<(pre|code)>.*?</\1>", "", doc.html, flags=re.S)
                    self.assertNotIn(raw, visible)


if __name__ == "__main__":
    unittest.main()
