# Legal and privacy documents

The client-facing documents for the dispute portal, written for the product as a bank would launch it:

| Document | What it covers |
|---|---|
| [Privacy notice](privacy-notice.md) | What personal information the portal collects, why, who it is shared with, how long it is kept, and the client's rights under POPIA |
| [Dispute terms and conditions](terms-and-conditions.md) | What can be disputed, the time limits, what happens after a dispute is lodged, outcomes, appeals and complaints |
| [Cookie policy](cookie-policy.md) | The cookies and browser storage the portal uses, and why it needs no consent banner |

## How to read them

- **This is a demonstration.** The portal runs on fictional data, moves no money and is not a product of any real
  bank. "The bank", "we" and "us" in these documents mean the bank that would offer the portal. Before launch, the bank
  would issue its own versions, reviewed by its legal and compliance teams; nothing here is legal advice.
- **Written for clients.** Plain South African English, short sentences, and the numbers a client relies on in tables,
  as the Consumer Protection Act's plain-language rule expects.
- **Honest about what exists.** Each document starts with what the demonstration does today. Features that are
  designed but not built yet are marked as planned.

## Why the documents are tested

A promise in the terms that the system does not keep is a complaint waiting to happen. So the documents are tied to
the code:

- [`DisputeTermsTests`](../../tests/Disputes.Domain.Tests/DisputeTermsTests.cs) reads the time limits, resolution
  times, appeal window and approval threshold in the terms and checks them against the rules the system applies. Change
  a rule without changing the terms, and the build fails.
- The cookie policy says the portal sets no cookies today. Tests on the gateway and the API prove that no response sets
  one, and a lint rule stops the web app using browser storage or `document.cookie`.
