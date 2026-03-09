# Rich Text Rendering Plan for VXChat

## Problem
Matrix messages can include `formatted_body` (HTML) alongside plain `body` (text).
VXChat currently only displays the plain text `body` in a simple TextBlock.
Formatted messages (bold, italic, code, links, tables, etc.) lose all formatting.

Additionally, many messages have only `body` with raw Markdown (`**bold**`, `*italic*`)
but no `formatted_body`. These also display as raw syntax today.

## Matrix HTML Subset
The `formatted_body` uses `format: "org.matrix.custom.html"` with these allowed tags:
- Inline: `b`, `strong`, `i`, `em`, `u`, `del`, `s`, `strike`, `code`, `span`, `font`, `a`, `br`, `sup`, `sub`
- Block: `p`, `div`, `blockquote`, `pre`, `h1`-`h6`, `hr`, `ul`, `ol`, `li`
- Table: `table`, `thead`, `tbody`, `caption`, `tr`, `th`, `td`
- Other: `img` (mxc:// only), `details`, `summary`
- Attributes: `data-mx-color`, `data-mx-bg-color`, `data-mx-spoiler`, `data-mx-maths`, `href`, `src`

Only present on `m.text`, `m.emote`, `m.notice` msgtypes. Many messages have no `formatted_body`.

## Why Not CommunityToolkit MarkdownTextBlock?
- **v7 Uno fork** (`Uno.CommunityToolkit.WinUI.UI.Controls.Markdown` 7.1.205): targets net7.0 + Uno 5.x only. Not compatible with our net9.0 + Uno 6.5 setup.
- **Labs rewrite** (`CommunityToolkit.Labs.WinUI.Controls.MarkdownTextBlock` 0.1.x): uses Markdig, actively developed toward 8.3 stable, but Windows-only (no Uno cross-platform support).
- **No net9.0 cross-platform MarkdownTextBlock exists** as of March 2026.

## Why Not RichTextBlock?
Uno 6.x has minimal `RichTextBlock` support — only `Blocks` property is implemented.
`InlineUIContainer` (needed for images, code blocks, tables inline) is not supported.
`Hyperlink` inline support is unclear. Not viable for full Matrix HTML rendering.

## Why Not Separate HTML Parser (HtmlAgilityPack)?
We considered parsing `formatted_body` HTML directly with HtmlAgilityPack. However:
- Messages with only `body` (Markdown) still need a Markdown parser
- This means two separate walkers to maintain
- Markdig can handle both paths via a single AST + custom extension (see below)

## Chosen Approach: Unified Markdig Pipeline with Matrix Extension

### Architecture

Both message types flow through a single Markdig AST, with a custom extension
that preserves Matrix-specific HTML features at 100% fidelity.

```
formatted_body (HTML)
    → ReverseMarkdown (HTML→Markdown, GFM mode, UnknownTags=PassThrough)
    → Markdig + MatrixHtmlExtension (Markdown→AST with custom nodes)
    → XAML walker (AST→native controls)

body (Markdown, no formatted_body)
    → Markdig + MatrixHtmlExtension (Markdown→AST)
    → XAML walker (AST→native controls)

body (plain text, no formatting)
    → plain TextBlock (no processing needed)
```

### How Matrix-Specific Tags Are Preserved (Zero Loss)

**Step 1 — ReverseMarkdown** converts standard HTML to Markdown. Tags it doesn't
understand pass through as raw HTML in the output:

| Matrix HTML | ReverseMarkdown Output |
|---|---|
| `<strong>bold</strong>` | `**bold**` (converted to Markdown) |
| `<em>italic</em>` | `*italic*` (converted) |
| `<del>strike</del>` | `~~strike~~` (converted, GFM) |
| `<a href="url">text</a>` | `[text](url)` (converted) |
| `<span data-mx-spoiler="hint">text</span>` | `<span data-mx-spoiler="hint">text</span>` (passthrough) |
| `<span data-mx-color="#f00">text</span>` | `<span data-mx-color="#f00">text</span>` (passthrough) |
| `<u>underline</u>` | `<u>underline</u>` (passthrough) |
| `<sup>text</sup>` | `<sup>text</sup>` (passthrough) |
| `<sub>text</sub>` | `<sub>text</sub>` (passthrough) |
| `<font color="#f00">text</font>` | `<font color="#f00">text</font>` (passthrough) |
| `<details><summary>t</summary>body</details>` | passthrough |

**Step 2 — Markdig** parses the Markdown. Standard syntax becomes structured AST
nodes. Raw HTML passthrough becomes `HtmlInline` nodes with the **full tag string
including all attributes** preserved in the `Tag` property:

- `**bold**` → `EmphasisInline` (structured)
- `<span data-mx-spoiler="hint">` → `HtmlInline { Tag = "<span data-mx-spoiler=\"hint\">" }`
- `</span>` → `HtmlInline { Tag = "</span>" }`
- Content between open/close → normal inline nodes (LiteralInline, etc.)

**Step 3 — MatrixHtmlExtension** (custom Markdig extension) hooks into
`DocumentProcessed`, walks the AST, finds `HtmlInline`/`HtmlBlock` nodes, parses
their `Tag` strings, and replaces them with custom structured AST nodes:

```csharp
public class MatrixHtmlExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        pipeline.DocumentProcessed += ProcessDocument;
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer) { }

    private void ProcessDocument(MarkdownDocument document)
    {
        foreach (var html in document.Descendants<HtmlInline>().ToList())
        {
            // Parse html.Tag: "<span data-mx-spoiler="hint">"
            // → Replace with SpoilerInline { Hint = "hint", Content = ... }
            // Parse html.Tag: "<span data-mx-color="#ff0000">"
            // → Replace with ColorInline { Color = "#ff0000", Content = ... }
        }
    }
}
```

### Custom AST Nodes for Matrix Features

| Matrix Feature | Custom AST Node | Source |
|---|---|---|
| `data-mx-color` | `ColorInline { Color, Content }` | Parsed from HtmlInline |
| `data-mx-bg-color` | `ColorInline { BackgroundColor, Content }` | Parsed from HtmlInline |
| `data-mx-spoiler` | `SpoilerInline { Hint, Content }` | Parsed from HtmlInline |
| `<u>` | `UnderlineInline { Content }` | Parsed from HtmlInline |
| `<sup>` | `SuperscriptInline { Content }` | Parsed from HtmlInline |
| `<sub>` | `SubscriptInline { Content }` | Parsed from HtmlInline |
| `<font color>` | `ColorInline { Color, Content }` | Parsed from HtmlInline |
| `<details>/<summary>` | `CollapsibleBlock { Summary, Content }` | Parsed from HtmlBlock |

### Dependencies
- **ReverseMarkdown** (NuGet `ReverseMarkdown`, MIT, 4.2M downloads, actively maintained)
  - Converts HTML to GitHub-Flavored Markdown
  - `GithubFlavored = true` for tables, strikethrough
  - `UnknownTags = PassThrough` preserves Matrix-specific tags as raw HTML
- **Markdig** (NuGet `Markdig`, BSD-2, 55M+ downloads, actively maintained)
  - Parses Markdown into structured AST
  - Extensible pipeline with custom parsers, renderers, and post-processors
  - Supports CommonMark + GFM extensions (tables, strikethrough, task lists, etc.)
  - `HtmlInline` / `HtmlBlock` nodes preserve raw HTML tags with full attributes

### XAML Mapping (AST Node → Control)

**Block-level (each becomes a child of the message StackPanel):**

| AST Node | XAML Control |
|---|---|
| `ParagraphBlock` | `TextBlock` with `Inlines` (Run, Bold, Italic, etc.) |
| `HeadingBlock` | `TextBlock` with scaled `FontSize` + `FontWeight.Bold` |
| `FencedCodeBlock` / `CodeBlock` | `Border` (dark bg) + `TextBlock` (monospace) |
| `QuoteBlock` | `Border` (left accent border) + inner `StackPanel` |
| `ListBlock` / `ListItemBlock` | `StackPanel` with bullet/number prefix |
| `Table` | `Grid` with `TextBlock`s in cells |
| `ThematicBreakBlock` | `Rectangle` (thin horizontal line) |
| `CollapsibleBlock` (custom) | Toggleable panel / Expander |

**Inline-level (each becomes an Inline in a TextBlock):**

| AST Node | XAML Inline |
|---|---|
| `LiteralInline` | `Run` |
| `EmphasisInline` (bold) | `Bold { Run }` |
| `EmphasisInline` (italic) | `Italic { Run }` |
| `CodeInline` | `Run` with monospace `FontFamily` + tinted foreground |
| `LinkInline` | `Hyperlink { Run }` or tappable styled `Run` |
| `LineBreakInline` | `LineBreak` |
| `ColorInline` (custom) | `Run` with `Foreground` / background brush |
| `SpoilerInline` (custom) | `Run` with blur/hidden style, tap to reveal |
| `UnderlineInline` (custom) | `Underline { Run }` |
| `SuperscriptInline` (custom) | `Run` with smaller `FontSize` + baseline offset |
| `SubscriptInline` (custom) | `Run` with smaller `FontSize` + baseline offset |

### Reference Implementation
The CommunityToolkit Labs `WinUIRenderer` does a similar AST-to-XAML walk:
https://github.com/CommunityToolkit/Labs-Windows/tree/main/components/MarkdownTextBlock

## Steps to Implement
1. Add `formatted_body` field to `TimelineEvent` model
2. Extract `formatted_body` from Matrix SDK events (both native and WASM services)
3. Add ReverseMarkdown + Markdig NuGet packages
4. Write `MatrixHtmlExtension` (Markdig extension for Matrix-specific HTML nodes)
5. Write `MatrixXamlRenderer` class (AST walker → XAML StackPanel of native controls)
6. Update timeline XAML templates:
   - If `formatted_body` exists: HTML → ReverseMarkdown → Markdig → XAML
   - Else if `body` has markdown: body → Markdig → XAML
   - Else: plain `TextBlock`
7. Style the custom controls to match VXChat dark theme
