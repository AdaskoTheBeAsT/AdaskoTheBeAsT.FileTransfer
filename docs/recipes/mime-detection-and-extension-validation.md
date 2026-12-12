# 🔬 Recipe: Multi-Layer MIME Detection & Strict Extension Validation

> **TL;DR:** Never trust `Content-Type` or `.pdf` in a filename. Inspect real file bytes with one or multiple detectors in parallel, get 3 structured fields (`MimeType`, `Extension`, `ExtensionMatchesMimeType`), and optionally reject mismatched extensions.

## 🎯 When to use this recipe

- ✅ You want to choose between native `libmagic` and 100% pure-managed .NET detectors (no native libraries in minimal/chiseled containers).
- ✅ You want defense-in-depth by combining two or more detectors in parallel (`Unanimous`, `Consensus`, or `FirstDetected`).
- ✅ You want to block polyglot / renamed uploads (for example, an executable renamed to `avatar.png` or a PNG renamed to `document.pdf`).

## 📦 Pick Your Detector Packages

| Package | Runtime | Strengths | Watch out for |
| --- | --- | --- | --- |
| `Detector.Libmagic` | Native (`libmagic`) | Broadest signature database including `text/plain`, scripts, and rare formats | Needs platform-compatible native `libmagic` binary |
| `Detector.FileSignatures` | Pure managed (.NET) | Strong binary, archive, OOXML (`.docx`/`.xlsx`/`.pptx`), and legacy CFB signatures + hardened OOXML manifest cap | Returns `null` for plain text (`text/plain`) |
| `Detector.ManagedCodeMimeTypes` | Pure managed (.NET, zero transitive NuGet deps) | Zero extra dependencies; covers binary headers, OOXML, CFB, RIFF/ISOBMFF, and text/XML/JSON heuristics | Smaller exotic format catalog than `libmagic` |

## 📐 The 3-Field Detection Contract

Every detector returns `UploadMimeDetectionResult` and the pipeline propagates all three values onto `ValidatedUpload`:

1. **`MimeType`** — normalized canonical MIME type detected from bytes (e.g. `"application/pdf"`).
2. **`Extension`** — canonical extension mapped from the detected MIME type (e.g. `".pdf"`).
3. **`ExtensionMatchesMimeType`** — `true` if the uploaded file name's extension is an accepted alias for `MimeType` (e.g. `.jpg` / `.jpeg` for `image/jpeg`), `false` if missing or mismatched.

## 🧩 Recipe 1: Pure-Managed Single Detector (Zero Native Dependencies)

Ideal for chiseled / distroless / Alpine containers where you do not want native `libmagic`:

```csharp
using AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;

.AddPipeline("images-and-docs", p => p
    .UseStaging("shared")
    .AllowMimeTypes("image/png", "image/jpeg", "application/pdf")
    .RequireMimeExtensionMatch() // Blocks "malware.exe" renamed to "photo.png" or missing extension
    .UseManagedCodeMimeTypesMimeDetector(new ManagedCodeMimeTypesUploadMimeDetectorOptions
    {
        InspectionBytes = 1024 * 1024, // 1 MiB (max 4 MiB)
    })
    .UseFileScanEngine(/* ... */))
```

## 🧩 Recipe 2: Parallel Multi-Detector Defense-in-Depth

Run `libmagic`, `FileSignatures`, and `ManagedCodeMimeTypes` concurrently over the exact same staged file (via zero-copy `ConcurrentStreamViews`):

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;

.AddPipeline("high-assurance-docs", p => p
    .UseStaging("shared")
    .AllowMimeTypes(
        "application/pdf",
        "image/png",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document")
    .RequireMimeExtensionMatch()
    .AddLibmagicMimeDetector()
    .AddFileSignaturesMimeDetector(new FileSignaturesUploadMimeDetectorOptions
    {
        InspectionBytes = 1024 * 1024,
        MaxOfficeOpenXmlManifestBytes = 256 * 1024, // Guards against ZIP bomb [Content_Types].xml
    })
    .AddManagedCodeMimeTypesMimeDetector()
    .UseParallelMimeDetectors()
    .UseMimeDetectionStrategy(UploadMimeDetectionStrategy.Consensus)
    .UseFileScanEngine(/* ... */))
```

## 🧠 Choosing the Right `UploadMimeDetectionStrategy`

| Strategy | Behavior | Best for |
| --- | --- | --- |
| **`Unanimous`** *(default)* | Every detector must return a non-null MIME type **and** all must agree. | Strict binary-only allowlists (e.g., PNG/PDF) where every detector supports every allowed format. |
| **`Consensus`** | At least one detector identifies a MIME type, and every non-null detector agrees (`null` = abstain). | Mixing `Libmagic` + `FileSignatures` when `text/plain` is allowed (`FileSignatures` abstains on plain text instead of rejecting). |
| **`FirstDetected`** | Uses the first non-null result in registration order. | Fast-path managed detector first with `Libmagic` as fallback. |

## 🛡️ Why `RequireMimeExtensionMatch()` Matters

Even if a user uploads a real PNG file, naming it `invoice.html` or `payload.svg` can confuse downstream systems or naive viewers. Calling `.RequireMimeExtensionMatch()` (or setting `UploadMimePolicyOptions.RequireExtensionMatch = true`) enforces that the original extension matches the detected bytes, rejecting mismatches with `415 Unsupported Media Type` (`MimeNotAllowed`).

[⬅️ Cookbook Index](README.md) · [Next: 🦠 Malware Scanning (ClamAV + YARA-X) ➡️](malware-scanning-clamav-yarax.md)
