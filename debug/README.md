# debug/

Scratch area for debugging scans and OCR. Drop images and PDFs in here; they are
gitignored (see `.gitignore` in this folder) so personal documents don't end up in the repo.

## Ocr.cs

A standalone C# script (a .NET 10 file-based app, no project needed) that reads an
image or PDF and prints the text it finds. OCR runs locally by default; nothing leaves
the machine unless you opt into the `claude` engine.

One-time setup on macOS:

```sh
brew install tesseract poppler   # tesseract = OCR engine, poppler = pdftoppm for PDF pages
brew install tesseract-lang      # optional: languages other than English
```

```sh
# from the repo root
dotnet run debug/Ocr.cs -- debug/scan.jpg
dotnet run debug/Ocr.cs -- debug/scan.pdf --out debug/scan.txt
dotnet run debug/Ocr.cs -- debug/scan.jpg --raw > debug/scan.txt
dotnet run debug/Ocr.cs -- debug/scan.jpg --engine claude   # compare against the AI
```

Supported inputs: `.jpg` `.jpeg` `.png` `.gif` `.webp` `.pdf`

### Engines

| Engine | How it works | Needs |
|---|---|---|
| `tesseract` (default) | Runs the `tesseract` CLI locally. PDFs are rasterised with `pdftoppm` at `--dpi` first. | `brew install tesseract poppler` |
| `claude` | Sends the file to Claude with a "transcribe verbatim" prompt, the same model/API path the app uses for suggestions. PDFs are sent as-is. | An Anthropic API key |

The Claude key is looked up in this order: `--key`, `ANTHROPIC_API_KEY`, then the app's
own `settings.json` (`~/Library/Application Support/PaperlessScanner/settings.json` on macOS).
The model follows the same rule and falls back to `claude-opus-5-5`.

### Options

| Flag | Meaning |
|---|---|
| `--engine tesseract\|claude` | OCR engine (default `tesseract`) |
| `--model <id>` | Claude model override |
| `--key <api-key>` | Anthropic API key override |
| `--lang <code>` | Tesseract language (default `eng`) |
| `--dpi <n>` | Rasterisation DPI for tesseract + PDF (default `300`) |
| `--out <path>` | Also write the text to a file |
| `--raw` | Print only the text, no headers or token stats |

The default output includes the model, token usage, elapsed time and a character/line
count, which is handy when comparing how different scan settings affect what the AI reads.
