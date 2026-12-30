# DumpBox — AI Smart Inbox

A single "dump everything" browser-based inbox powered by **ASP.NET Core (.NET 8)**, **SQLite**, and **Google Gemini AI**.

No folders, no notebooks, no categories — just capture anything in one place and ask natural-language questions later.

## Features

- **Universal Capture:** Dump a single line, bullet points, paragraphs, website URLs, files, or images (drag & drop, attach button, or `Ctrl+V` clipboard paste).
- **Smart Search (Ask Gemini):** Ask natural-language questions like `"data analysis AI"` or `"chart tool I saved"`. Combines Gemini embeddings (semantic similarity) + keyword matching, then asks Gemini to give you a direct answer with the exact matching items and links.
- **Image & PDF Understanding:** When a Gemini API key is configured, uploaded images and PDFs are automatically summarized by Gemini Vision so they become searchable.
- **Plain-Text File Extraction:** `.txt`, `.md`, `.csv`, `.json`, `.sql`, and code files are indexed directly.
- **Local-First SQLite Storage:** Everything lives in `data/inbox.db` and `data/uploads/`.
- **Graceful Fallback:** Works immediately with local keyword search even before you add a Gemini API key.

## Run Locally

```powershell
cd e:\antigravity\flow\smart-inbox
dotnet run
```

Open the URL printed in the terminal (e.g., `http://localhost:5000`), click the **Settings** gear icon, and paste your free Google Gemini API key from [Google AI Studio](https://aistudio.google.com/apikey).

Alternatively, set the `GEMINI_API_KEY` environment variable before running `dotnet run`.
