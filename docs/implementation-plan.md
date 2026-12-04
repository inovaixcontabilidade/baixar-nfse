# Painel NFS-e local Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a Windows local panel that downloads only issued NFS-e XMLs for an editable date range, defaulting to the previous full month.

**Architecture:** .NET 8 ASP.NET Core local executable serves a static HTML panel and calls the official ADN contributor distribution API with in-memory mTLS certificate material. XML files are stored by CNPJ and issue month; the NSU cursor is persisted locally for resumable scans.

**Tech Stack:** .NET 8, ASP.NET Core, System.Text.Json, X509Certificate2, HttpClient, XML APIs, HTML/CSS/JavaScript, built-in .NET test tooling.

**Spec:** `docs/design.md`

## Global Constraints

- Bind only to localhost/loopback.
- Never persist or log the A1, password, or credentials.
- Do not overwrite existing divergent XML files.
- Filter by exact issuer CNPJ and inclusive date range.
- Default dates cover the prior complete month.

## Review Focus

- Invalid, expired, or unauthorized PFX must show a safe actionable error; no secret may appear in logs or HTTP output.
- Malformed or unsupported API payload must not advance the NSU cursor.
- Date boundaries include both the first and last calendar day; missing XML date excludes the document.
- Canceled scans preserve already downloaded XMLs and can resume without duplication.
- A selected CNPJ different from certificate owner requires valid authorization; report API errors without leaking certificate details.

---

### Task 1: Domain rules and XML processing

**Files:**
- Create: `src/NfseRules.cs`
- Test: `tests/NfseRulesTests.cs`

**Interfaces:**
- Produces `PreviousCompleteMonth(DateOnly today)`, CNPJ normalization, XML validation and issue-date/CNPJ extraction.

- [ ] Write tests for previous-month boundaries, valid/invalid CNPJ format, emitter filtering, inclusive date range and malformed XML.
- [ ] Run tests and confirm expected failures.
- [ ] Implement the rules with `XDocument` and XML namespace handling.
- [ ] Run focused tests and confirm pass.

### Task 2: ADN client and safe storage

**Files:**
- Create: `src/AdnClient.cs`, `src/DownloadStore.cs`
- Test: `tests/AdnClientTests.cs`, `tests/DownloadStoreTests.cs`

**Interfaces:**
- ADN client accepts base environment, certificate bytes/password, target CNPJ, last NSU and cancellation token; returns parsed documents and next cursor.
- Store writes XML atomically, skips identical files and refuses divergent overwrite.

- [ ] Test the documented response schema and GZip/Base64 extraction with fixtures; assert API failures do not advance cursor.
- [ ] Run tests and confirm failures.
- [ ] Implement mTLS with `EphemeralKeySet`, NSU traversal and atomic XML persistence.
- [ ] Run focused tests and confirm pass.

### Task 3: Local panel and executable delivery

**Files:**
- Create: `src/Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`, `Start.bat`, `README.md`, `tests/PanelTests.cs`
- Modify: project file as needed.

**Interfaces:**
- Local API starts/cancels a scan and reports progress/results; UI collects only transient certificate credentials and exposes environment, CNPJ, editable dates and output folder.

- [ ] Test local-only binding, previous-month date defaults and validation boundaries.
- [ ] Run the application tests and confirm expected failures.
- [ ] Implement panel, live progress, cancellation, result list and output-folder opening.
- [ ] Run tests and build a Windows executable.
- [ ] Inspect app startup and UI locally; document that Portal Nacional/A1 live access remains unverified until the user runs it with an authorized certificate.
