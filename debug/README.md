debug scripts   

need tesseract and a pdf reader like poppler to run these.

Summarize.cs runs a local model through llama.cpp. Presets: --model xsmall (SmolLM2-360M base model, ~390 MB, continues text rather than following instructions), small (Qwen2.5 0.5B, ~490 MB) or medium (Qwen2.5 1.5B, ~1.1 GB, default). Each is downloaded once into ~/Library/Application Support/PaperlessScanner/models and then runs fully offline; set PAPERLESS_OFFLINE=1 to block even that download.

They are for debug reasons and not meant to be used in production.
