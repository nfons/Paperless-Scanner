# Paperless Scanner

A desktop application that streamlines the process of scanning documents and uploading them to Paperless-ngx. I got Tired of having to scan papers, then login to paperless, and then upload, and then delete the scanned doc? This app does it all for you in one seamless workflow.

Runs on **Windows** and **macOS**.

## Before:
<img src="docs/images/diagram.png" alt="drawing" width="500"/>

## After
<img src="docs/images/scanner-diagram.png" alt="drawing" width="500"/>

## Features

- **One-click scanning**: pick your scanner, press Scan. Flatbed, document feeder and double-sided scanning, with pages collected into a single PDF
- **Check before you send**: page preview with thumbnails, rotate and remove pages, scan more pages into the same document
- **AI-filled details**: an AI model reads the first page and suggests a title, date, correspondent, document type and tags. Works with Anthropic Claude, OpenAI, Google Gemini, or a self-hosted OpenAI-compatible server such as Ollama
- **Direct Paperless-ngx upload**: details are sent along with the document; correspondents, types and tags that don't exist yet are created for you
- **Upload existing files** too, or save a scan as a PDF on your computer
- **Guided settings page**: test your Paperless connection and AI provider before saving, with plain-language error messages
- **Light and dark themes**

## Screenshots

<img src="docs/images/scan.png" alt="Scan page with a three-page document and AI-suggested details" width="700"/>

<img src="docs/images/settings.png" alt="Settings page" width="700"/>

<img src="docs/images/scan-dark.png" alt="Scan page, dark theme" width="700"/>

## Installation

Download the latest build from the [Releases](https://github.com/nfons/Paperless-Scanner/releases) page:

- **Windows**: `paperless-scanner-windows.zip` – unzip and run `paperless-scanner.exe`
- **macOS (Apple silicon)**: `paperless-scanner-macos-arm64.zip`
- **macOS (Intel)**: `paperless-scanner-macos-x64.zip`

The macOS builds are not notarized. The first time, right-click the app and choose **Open**, then confirm.

### Prerequisites

- A scanner connected by USB or on your network
- A Paperless-ngx instance
- Optional: a Claude, OpenAI or Google Gemini API key, or a local model server, for AI suggestions

### Setup

1. Open **Settings** in the app.
2. Enter your Paperless-ngx **server address** (including `http://` or `https://`) and **API token**.
   In Paperless-ngx, click your user name in the top right, choose **My Profile**, and copy the **API Auth Token**.
3. Press **Test connection** to make sure it works.
4. Optional: pick an **AI provider**, enter its key (or endpoint and model for a self-hosted server) and press **Test**.
5. **Save changes**.

Upgrading from the Python version? If a `config.yaml` sits next to the app, its settings are imported automatically the first time you start it.

## Supported Scanners

| | Windows | macOS |
|---|---|---|
| USB scanners | WIA drivers | SANE backends (bundled) |
| Network scanners | AirScan / eSCL | AirScan / eSCL |

Every scanner the app can reach shows up in one list; there is no driver to choose.

Tested on Windows with:

### Brother
- DS940DW
- DS640
- RDS740D
### Epson
- ES50
### HP
- HPPS200

macOS support is new. If your scanner doesn't show up there, please open an issue with the model.

## Usage

1. **Pick your scanner** in the top bar (the app remembers it).
2. Choose where the pages are: **Flatbed**, **Feeder**, or **Feeder, both sides**. Resolution, color and paper size are under **Quality**.
3. Press **Scan**. Press **Scan more pages** to add to the same document.
4. Check the pages. **Rotate** or **Remove page** if needed.
5. Review the **document details**. If AI suggestions are on they are filled in for you; edit anything that is off.
6. Press **Upload to Paperless**.

**Open file** uploads a PDF or image you already have instead of scanning.

### AI suggestions

Choose one provider in Settings:

- **Claude**: needs an API key from the Claude Console (platform.claude.com). Default model `claude-opus-5-5`; `claude-sonnet-5-5` and `claude-haiku-5-5` cost less per scan.
- **OpenAI**: needs an API key from platform.openai.com. Default model `gpt-4o-mini`.
- **Google Gemini**: needs an API key from Google AI Studio. Default model `gemini-2.5-pro`.
- **Self-hosted**: any OpenAI-compatible endpoint and a vision-capable model, for example Ollama at `http://localhost:11434/v1` with `llama3.2-vision`.

Only the first page of a document is sent to the provider, and only the selected provider's key is stored. Turn off "Suggest details automatically" if you'd rather press **Suggest** yourself.

### Where settings are stored

- Windows: `%APPDATA%\PaperlessScanner\settings.json`
- macOS: `~/Library/Application Support/PaperlessScanner/settings.json`

The file contains your API token and key in plain text, readable by your user account.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run --project src/PaperlessScanner            # run the app
dotnet run --project src/PaperlessScanner -- --demo  # run with a pretend scanner, no hardware needed
dotnet test                                          # run the tests
```

Packaging (also available as `make` targets):

```bash
# Windows: a single self-contained paperless-scanner.exe in publish/win-x64
dotnet publish src/PaperlessScanner -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/win-x64

# macOS (run on a Mac): "Paperless Scanner.app" and a zip in publish/
./build/package-macos.sh osx-arm64   # or osx-x64
```

Publishing a GitHub release builds and attaches the Windows and macOS packages automatically.

## Project Structure

```
src/
├── PaperlessScanner/            # Avalonia UI: windows, pages, styles
│   ├── Views/                   # MainWindow, ScanView, SettingsView
│   └── Styles.axaml             # shared look (cards, buttons, notices)
└── PaperlessScanner.Core/       # everything without a window
    ├── Scanning/                # scanner access (NAPS2.Sdk), PDF export, demo scanner
    ├── Ai/                      # Claude / OpenAI / Gemini / self-hosted document analysis
    ├── Paperless/               # Paperless-ngx REST client
    ├── Services/                # settings storage, config.yaml import
    └── ViewModels/              # page logic, unit-tested without a UI
tests/PaperlessScanner.Tests/    # unit tests + off-screen UI smoke tests
build/                           # macOS app bundle packaging
```

The tests render the real window off-screen and save a PNG of each step to `tests/PaperlessScanner.Tests/bin/<config>/net10.0/screenshots`, which is handy when changing the UI.

## Troubleshooting

**Scanner not detected**:
- Ensure your scanner is connected and powered on, then press the refresh button next to the scanner list
- Windows: check that the scanner's WIA driver is installed (it should appear in Windows "Printers & scanners")
- macOS: allow the app to find devices on your local network when asked; network scanners need AirScan/eSCL enabled

**Upload fails**:
- Open Settings and press **Test connection**; the message tells you whether the address or the token is the problem
- Ensure the API token's user is allowed to add documents

**AI suggestions not working**:
- Open Settings and press **Test** in the AI section
- Self-hosted: make sure the model can read images and the endpoint ends in `/v1`
- Check that you have API credit left with your provider

### Contributing

1. Fork the repository
2. Create a feature branch
3. Make your changes
4. Test thoroughly, run unit tests
5. Submit a pull request

## License

Released under GPL v3. See [License.md](License.md) for details.

## Acknowledgments
- Stackoverflow for bunch of stuff
- https://github.com/soachishti/pyScanLib for some guidance
- [NAPS2.Sdk](https://www.naps2.com/sdk) for cross-platform scanning and [Avalonia](https://avaloniaui.net/) for the UI
