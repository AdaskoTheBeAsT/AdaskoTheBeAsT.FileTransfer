# 0006: Three-field MIME detection (`MimeType`, `Extension`, `ExtensionMatchesMimeType`) & pluggable detectors

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Relying on HTTP `Content-Type` headers or file extensions lets attackers upload malicious payloads disguised as benign files. At the same time, forcing native `libmagic` as the sole detector blocks teams running minimal/chiseled containers or strict pure-managed environments. Furthermore, returning only a MIME string leaves applications guessing the canonical extension or re-implementing fragile extension-to-MIME matching logic (e.g., `.jpg` vs `.jpeg`, `.tif` vs `.tiff`).

## Decision

1. **Pluggable `IUploadMimeDetector` with three first-party packages**:
   - `Detector.Libmagic` — native `libmagic` with broadest signature database (including `text/plain` and scripts).
   - `Detector.FileSignatures` — pure-managed detection with strong binary/OOXML/CFB support, custom `Formats` allowlist, and hardened OOXML `[Content_Types].xml` decompressed size cap (`MaxOfficeOpenXmlManifestBytes`, default `256 KiB`, max `1 MiB`) to prevent ZIP-bomb DoS during detection.
   - `Detector.ManagedCodeMimeTypes` — pure-managed, zero-transitive-NuGet-dependency detector covering binary headers, OPC/OOXML, CFB, RIFF/ISOBMFF, and text/XML/JSON heuristics.
2. **Structured 3-field detection result (`UploadMimeDetectionResult`)**:
   - Every detector returns `MimeType`, canonical `Extension` (via `UploadMimeExtensionMap`), and `ExtensionMatchesMimeType` (comparing the uploaded filename's extension against accepted aliases for the detected MIME type).
   - All three fields propagate onto `ValidatedUpload` so downstream apps and HTTP responses receive authoritative content metadata.
3. **Optional strict extension enforcement**:
   - `UploadMimePolicyOptions.RequireExtensionMatch` (`.RequireMimeExtensionMatch()`) rejects uploads with missing or mismatched extensions with `UploadError.MimeNotAllowed` (`415`).
4. **Bounded inspection window**:
   - Pure-managed detectors cap stream inspection (`DefaultInspectionBytes = 1 MiB`, `MaximumInspectionBytes = 4 MiB`) so huge uploads cannot stall detection or exhaust memory.

## Alternatives Considered

1. **Keep `libmagic` hardcoded in core**: Breaks chiseled containers and environments unable to ship native binaries. Rejected.
2. **Return only `string?` MIME type**: Forces every caller to maintain separate MIME-to-extension tables and duplicate spoofed-extension checks. Rejected.

## Consequences

- ✅ Developers can pick native breadth (`Libmagic`), pure-managed OOXML depth (`FileSignatures`), or zero-dependency simplicity (`ManagedCodeMimeTypes`) — or combine them.
- ✅ Eliminates polyglot/renamed-extension bypasses with a single `.RequireMimeExtensionMatch()` toggle.
- ✅ Protects against ZIP bombs during OOXML MIME inspection.
