# Reviewing the Dispute Portal in 10 minutes

A Transactions Dispute Portal: clients view their transactions, dispute them, and follow every dispute on a full
timeline. Consultants work the cases on a staff workbench. All data is fictional and nothing here is a Capitec product.

## 1. Run it (about a minute, no build)

You need Docker. Then:

    docker run -p 127.0.0.1:8080:8080 ghcr.io/johnnybooks-star/dispute-portal-demo:latest

Open http://localhost:8080. No Docker? Open the repository in a GitHub Codespace (Code, Codespaces, Create) and the
portal starts there. To build it yourself instead: `docker build -t dispute-portal . && docker run -p 8080:8080 dispute-portal`.

## 2. Try it (about three minutes)

1. Look at the transactions, pick one, and lodge a dispute. Notice the deadline and the plain-language next steps.
2. Open the dispute and read its timeline. Add a supporting document (a PNG or PDF; try renaming a program to .pdf).
3. Open the staff workbench at http://localhost:8080/#/staff, pick a fictional consultant, take the next case and
   uphold it. A credit above R5,000 goes to a supervisor, who cannot approve their own request.

## 3. Read these five things (about four minutes)

| Open | To see |
|---|---|
| `README.md` | The architecture, and a control table where every claim links to its code and the test that proves it |
| `src/Disputes/Disputes.Domain/Dispute.cs` and `DisputePolicy.cs` | The business rules, plain C# with no database, written test first |
| `docs/adr/` (31 short decision records) | Why each choice was made, and what was rejected |
| `docs/threat-model.md` | The attacks considered, the controls, and the risks accepted on purpose |
| `.github/workflows/` | CI: build, tests, CodeQL, Semgrep, secret scan, container stack, a real Kubernetes cluster, signed images |

## 4. Run the tests (optional)

    dotnet test --solution DisputePortal.slnx
    npm --prefix web ci && npm --prefix web run lint

Some back-end tests start Kafka, Valkey and an S3 store in containers, so they need Docker. CI runs everything.

## 5. What is built, configured and only designed

- **Built and tested:** the client and staff flows, the rules and the PostgreSQL schema, the outbox and Kafka events,
  notifications, document uploads with scanning and write-once storage, sign-in through the gateway, the Helm chart on
  a real cluster in CI, and signed container images.
- **Configured, not run:** the AWS infrastructure (Terraform is validated, scanned and tested, but never applied
  because it costs money) and two cluster policies that are only checked against their schema.
- **Simulated on purpose:** core banking and the card scheme (a bank simulator) and the demo's identity.
- **Accepted risks, written down:** see the residual risks in `docs/threat-model.md`.
