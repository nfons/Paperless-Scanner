# Paperless Scanner

[![Unit Tests](https://github.com/nfons/Paperless-Scanner/actions/workflows/test.yml/badge.svg)](https://github.com/nfons/Paperless-Scanner/actions/workflows/test.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](License.md)

A desktop application for Windows and macOS that scans documents and uploads them to [Paperless-ngx](https://docs.paperless-ngx.com/) in a single step.

Without it, adding a paper document to Paperless-ngx means scanning it, signing in to Paperless-ngx, uploading the file, filling in its details, and deleting the local copy. Paperless Scanner replaces that with: scan, review, upload.

<img src="docs/images/scan.png" alt="Scan page showing a three-page document with AI-suggested details" width="700"/>

## Contents

- [Features](#features)
- [Installation](#installation)
- [Configuration](#configuration)
- [Usage](#usage)
- [AI suggestions](#ai-suggestions)
- [Supported scanners](#supported-scanners)
- [Building from source](#building-from-source)
- [Troubleshooting](#troubleshooting)
- [Contributing](#contributing)
- [License](#license)

## Features

- **Scanning**: Most Scanners should be supported. AirScan only on macOS
- **AI-suggested details**: an AI model reads the first page and proposes a title, date, correspondent, document type and tags. Supports Anthropic Claude, OpenAI, Google Gemini, self-hosted OpenAI-compatible servers such as Ollama, and a fully local option (Tesseract OCR plus a small language model that runs inside the app).
- **Paperless-ngx upload**: details are sent with the document. Correspondents, document types and tags that do not exist yet are created automatically. 
- **Existing files**: upload a PDF or image from disk, or save a scan locally as a PDF.
- **More to come**

### How it changes the workflow

| Before | After |
|---|---|
| <img src="docs/images/diagram.png" alt="Workflow without Paperless Scanner" width="380"/> | <img src="docs/images/scanner-diagram.png" alt="Workflow with Paperless Scanner" width="380"/> |

### Screenshots

<img src="docs/images/settings.png" alt="Settings page" width="700"/>

<img src="docs/images/scan-dark.png" alt="Scan page in the dark theme" width="700"/>

## Installation

### Requirements

- Windows 10 or later, or macOS (tested in apple arm)
- A scanner connected by USB(windows) or Wireless (airscan: macOS, windows)
- A running Paperless-ngx instance
- Optional, for AI suggestions: an API key for Claude, OpenAI or Google Gemini, or a local model server. The Local LLM option needs nothing extra.

### Download

Download the latest build from the [Releases](https://github.com/nfons/Paperless-Scanner/releases) page.

| Platform | File | Notes |
|---|---|---|
| Windows | `paperless-scanner-windows.zip` | Unzip and run `paperless-scanner.exe` |
| macOS (Apple silicon) | `paperless-scanner-macos-arm64.zip` | See the note below |

**IMPORTANT** The macOS builds are not notarized. On first launch, right-click the app, choose **Open**, and confirm modern macOS might still decline to open. Go to Settings > Privacy and Security and enable the app.

<img src="docs/images/osxerror.png" alt="Scan page showing a three-page document with AI-suggested details" width="200"/>
<img src="docs/images/settingfix.png" alt="Scan page showing a three-page document with AI-suggested details" width="200"/>

## Configuration

1. Open **Settings** in the app.
2. Enter the Paperless-ngx **server address**, including `http://` or `https://`, and an **API token**. To find the token in Paperless-ngx, click your user name in the top right, choose **My Profile**, and copy the **API Auth Token**.
3. Select **Test connection** to verify the address and token.
4. Optional: choose an **AI provider**, enter its API key (or the endpoint and model for a self-hosted server), and select **Test**.
5. Select **Save changes**.

### Migrating from the Python version

If a `config.yaml` from the earlier Python version is located next to the application, its settings are imported automatically on first start.

### Settings location

| Platform | Path |
|---|---|
| Windows | `%APPDATA%\PaperlessScanner\settings.json` |
| macOS | `~/Library/Application Support/PaperlessScanner/settings.json` |

The file stores the API token and AI key in plain text and is readable by your user account...so be warned

## Usage

1. Select a scanner in the top bar. The application remembers the last one used.
2. Choose the paper source: **Flatbed**, **Feeder**, or **Feeder, both sides**. Resolution, color mode and paper size are under **Quality**.
3. Select **Scan**. Use **Scan more pages** to add to the same document.
4. Review the pages, and use **Rotate** or **Remove page** where needed.
5. Review the document details. With AI suggestions enabled they are filled in automatically and remain editable.
6. Select **Upload to Paperless**.

To upload a PDF or image that already exists on disk, use **Open file** instead of scanning.

## AI suggestions

One provider can be selected in Settings.

| Provider | Requires | Default model |
|---|---|---|
| Claude | API key from the [Claude Console](https://platform.claude.com/) | `claude-opus-5-5` |
| OpenAI | API key from [platform.openai.com](https://platform.openai.com/) | `gpt-4o-mini` |
| Google Gemini | API key from [Google AI Studio](https://aistudio.google.com/) | `gemini-2.5-pro` |
| Self-hosted | An OpenAI-compatible endpoint and a vision-capable model, for example Ollama at `http://localhost:11434/v1` with `llama3.2-vision` | None |
| Local LLM | Nothing to install. Tesseract OCR ships inside the app; the language model is downloaded from Hugging Face once. On Windows the Microsoft Visual C++ 2015-2022 runtime must be present, which it is on nearly every PC. | Qwen2.5 1.5B Instruct, ~1.1 GB (a ~490 MB 0.5B option is quicker but misses details more often) |

With **Local LLM**, the first page is read with the bundled [Tesseract OCR](https://tesseract-ocr.github.io/) engine and the resulting text is given to a small Qwen2.5 model running inside the app through llama.cpp. Nothing leaves the machine; the only download is the model file, kept in the app's `models` folder next to the settings file.

The Tesseract binaries and English language data are not kept in this repository. The first build downloads pinned, checksum-verified copies (the TesseractOCR NuGet package for Windows, the self-contained dylibs from the tesserocr wheel for macOS, and `eng.traineddata` from tessdata_fast) into `obj/` and copies them into the output. See the `AcquireTesseractNatives` target in `src/PaperlessScanner.Core/PaperlessScanner.Core.csproj`.


Under **Details to suggest**, turn individual details (title, date, correspondent, document type, tags) on or off. The AI is only asked for, and only fills in, the details that are on; with all of them off it is not used.

Privacy and storage:

- Only the first page of a document is sent to the provider.
- Only the selected provider's key is stored.


## Supported scanners

Every scanner the application can reach appears in a single list; there is no driver to select.

| Connection | Windows | macOS |
|---|---|---|
| USB | WIA drivers | Un-tested |
| Network | AirScan / eSCL | AirScan only |

Tested on Windows with (*all others should work as well):

| Manufacturer | Models |
|---|---|
| Brother | DS940DW, DS640, RDS740D |
| Epson | ES50 |
| HP | HPPS200 |

macOS support is new. If a scanner is not detected on macOS, please open an issue and include the model.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run --project src/PaperlessScanner            # run the application
dotnet run --project src/PaperlessScanner -- --demo  # run with a simulated scanner; no hardware needed
dotnet test                                          # run the tests
```

### Packaging

The same builds are available as `make` targets: `make publish-windows`, and on a Mac `make publish-macos` (Apple silicon) or `make publish-macos-intel`.

```bash
# Windows: a single self-contained paperless-scanner.exe in publish/win-x64
dotnet publish src/PaperlessScanner -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/win-x64
```

The Windows exe carries everything the Local LLM provider needs (Tesseract, its English data and llama.cpp). On first launch it unpacks its contents to `%TEMP%\.net\paperless-scanner\` and runs from there; `PaperlessScanner.csproj` turns this on for every single-file publish and fails the publish if any of those files are missing.

The macOS targets produce `Paperless Scanner.app` and a zip in `publish/`. Publishing a GitHub release builds the Windows and macOS packages and attaches them to the release.



## Troubleshooting

**The scanner is not detected**

- Confirm the scanner is connected and powered on, then select the refresh button next to the scanner list.
- Windows: confirm the scanner's WIA driver is installed. The scanner should appear under **Printers & scanners**.
- macOS: allow the application to find devices on the local network when prompted. Network scanners need AirScan/eSCL enabled.

**The upload fails**

- Open Settings and select **Test connection**. The message indicates whether the address or the token is at fault.
- Confirm the token's user has permission to add documents.

**AI suggestions do not appear**

- Open Settings and select **Test** in the AI section.
- Self-hosted: confirm the model accepts images and the endpoint ends in `/v1`.
- Confirm the provider account has API credit remaining.

## Contributing

Contributions are welcome.

1. Fork the repository and create a feature branch.
2. Make your changes and add tests where applicable.
3. Run `dotnet test` and confirm all tests pass.
4. Open a pull request describing the change.

## License

Released under the GNU General Public License v3. See [License.md](License.md) for details.

## Acknowledgments

- [NAPS2.Sdk](https://www.naps2.com/sdk) for cross-platform scanning
- [pyScanLib](https://github.com/soachishti/pyScanLib) for guidance on the original Python version
