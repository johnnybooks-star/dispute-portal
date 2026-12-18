# ADR-0030: Supporting documents, scanned and kept write-once

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

A till slip, a bank statement or a screenshot of a cancellation email often decides a dispute. The client must be
able to add one from their phone; a consultant must be able to open it; and the bank must be able to show, years
later, exactly what the client sent. A file upload is also the widest door into a bank's systems: anything can be
sent, named anything, with any claimed type.

## Decision

1. **The client adds documents to their own open dispute**, a declined one included (it may support an appeal): up to
   five, each a PDF, JPEG or PNG of up to 5 MB. An `EvidenceAdded` event records it on the timeline, so it is audited
   and published like any change; the file name is free text, so the audit trail keeps only its fingerprint, and the
   published event carries neither name nor content.
2. **Checked before anything is kept, cheapest first:** the size; the real type, from the file's first bytes, never
   from its name or the type the browser claims; anything in a PDF that can run code or carry other files
   (JavaScript, launch actions, embedded files, rich media, XFA), with `#xx`-escaped names decoded first; the
   dispute's rules; then a ClamAV scan over clamd's `INSTREAM`. A document that fails any check is not stored. If the
   scanner or the store does not answer, nothing is kept and the client is asked to try again (503).
3. **Kept write-once.** S3 with Object Lock in compliance mode, for seven years by default: nobody can change or
   delete a document before then, the bank's administrators included. The bucket's default retention locks every
   object, and the API also sets retention on each object it stores. The API refuses to start against a bucket
   without Object Lock. Each object carries its SHA-256, which S3 checks on arrival; the API checks it again every
   time a document is read, and never serves one that no longer matches.
4. **Nothing the client typed reaches storage.** The object key is built from the dispute's id and the document's id.
   The name shown is cleaned (no path, no control or text-direction characters) and always ends in the extension of
   what the file really is.
5. **Downloads go through the API**, after the same ownership check as everything else, as attachments with
   `Cache-Control: no-store`. The browser saves the file instead of opening it in the app's origin.
6. **Least privilege throughout.** In AWS the API reaches the bucket through its own Pod Identity role, which may
   put, set retention and get, and never delete; no key exists. The record of each document is append-only (grants
   and triggers), and a dispute with documents cannot be deleted.
7. **Only the upload route takes a large body**, at the gateway and in the API (5 MB plus the form). Every other
   request keeps the 64 KiB limit. At the WAF, the rules that read the body do not block on that route (POST only); each managed group runs once and
   one rule blocks on their labels for every other request.
8. **Locally, SeaweedFS stands in for S3.** MinIO's community edition was archived in 2026, its images withdrawn and
   the last one left with an unpatched vulnerability, so it cannot be pinned in good conscience. SeaweedFS is Apache
   2.0, has an official image and supports Object Lock in compliance mode. The single-container demo keeps documents
   in a local read-only folder without a scan, and staff see them marked as not checked.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| S3 with Object Lock, through the API (chosen) | Tamper-proof by the store itself; one ownership check; scanned before kept | Every byte passes through the API (fine at 5 MB) |
| Presigned URLs, straight from the browser to S3 | No load on the API | The scan would come after storing; the bucket becomes reachable from browsers |
| Documents in PostgreSQL | One store | Large rows in the transactional database; no write-once guarantee an administrator cannot undo |
| Scan after storing, in the background | Faster upload | Malware kept until scanned; a "pending" state for staff to understand |
| Trust the file extension or the browser's type | Simple | Both are chosen by the sender |
| MinIO locally | Widely known | Archived, images withdrawn, an unpatched CVE in the last one |

## Consequences

- A document can never be removed, even at a client's request, until its retention ends. Data protection law allows
  this for records a bank must keep; the privacy notice says so.
- If storing succeeds and saving the record fails, the file stays in the bucket, locked and referenced by nothing.
  The opposite order could record a document that was never kept.
- ClamAV needs about 1.5 GB of memory and downloads signatures on start. In AWS the bank's security team runs it; the
  chart only needs its address.
- The PDF check opens compressed object streams (within a 16 MB budget) and refuses a PDF it cannot read through,
  such as one that is password protected; an honest scanned form is sometimes refused too, with a message saying why.
  A link in a PDF (`/URI`) is allowed, as most real PDFs have them, and documents are only ever downloaded.
- Pictures must end where the format ends, so no file can follow one. A full decode and re-encode would also remove
  hidden data, but needs an image library with a commercial licence, so it stays a residual risk.
- Uploads for one dispute are serialised by a row lock while the file is stored and the record saved, so racing
  requests cannot leave locked files that nothing refers to. Each API instance runs at most eight uploads at once
  and answers the rest 503 with a retry time. The ownership and document-count checks run before the file is read.
- Each time staff open a client's document, an event records who opened which document of which dispute. Staff are
  not limited to assigned cases, as the team covers each other's clients (ADR-0023); the log makes misuse visible.

## How it is proven

- `EvidenceTests` and `EvidenceInspectionTests` (domain): the rules, the cleaned name, the storage key, the type from
  bytes, PDF active content (the `#xx` decoding was switched off once and its test failed).
- `EvidenceApiTests`: a round trip byte for byte as an attachment; a renamed program, a scripted PDF, a picture with a
  file after it and a sixth document turned away with nothing kept; racing uploads keep one file; the upload limit; If-Match; nobody else can add or open; staff can; a tampered file is never
  served; the record cannot be changed.
- `ClamAvScannerTests`: clean, found, scanner error, scanner missing, scanner hanging, against a stand-in clamd.
- `S3EvidenceStoreTests` (SeaweedFS in CI): exact round trip; compliance-mode retention; not even the administrator
  can delete; the service refuses a bucket without Object Lock.
- Gateway: 5 MB passes on the upload route only; 6 MB is refused with a kind reason.
- A browser test adds a document and downloads the same bytes; CI on the compose stack adds one through the gateway,
  sees it scanned clean by ClamAV, finds it in the locked bucket, downloads it unchanged, and has ClamAV find EICAR.
  The demo image and kind add one too. The chart refuses no bucket, no scanner outside demo mode, and plain HTTP.
