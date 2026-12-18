# mes-localllm — On-Premise Insurance Document AI (LoRA + Microsoft Agent Framework)

> **Open-Source Reference Architecture by [Mesoft](https://mesoft.dev)**
> Privacy-first, zero-data-egress PDF classification, auditing, and optional Frontier LLM escalation built with **LoRA Fine-Tuning**, **.NET 10 + Microsoft Agent Framework**, **PostgreSQL**, and **React + Vite + Tailwind**.

---

## Why This Project Exists

Regulated industries such as **insurance, banking, and healthcare** handle highly sensitive customer PDFs (policies, claim reports, damage assessments, repair invoices, health pre-authorizations containing Turkish **TCKN**, **IBAN**, and medical diagnoses under **KVKK / GDPR**).

**mes-localllm** demonstrates how enterprises can:
1. **Fine-tune a compact local LLM with LoRA** (`Qwen2.5-3B-Instruct` + PEFT/TRL) on domain-specific Turkish insurance documents (*MesGuard Sigorta A.Ş.* — fictional showcase insurer).
2. **Orchestrate multi-agent document workflows in .NET 10** using the official **Microsoft Agent Framework (`Microsoft.Agents.AI`)** + `Microsoft.Extensions.AI`.
3. **Guarantee Zero Data Egress by default**: PDF extraction, classification, and compliance auditing run 100% locally via Ollama/vLLM — no customer data ever leaves your network.
4. **Support Governed Frontier Escalation (Opt-In)**: When a complex legal/coverage dispute requires a Frontier model (e.g., GPT-4o / Claude / Gemini via user-supplied API key), the pipeline enforces a strict `DataEgressPolicy` (`LocalOnly` | `RedactedFrontier` | `AllowFrontier`) with automatic Turkish **KVKK PII redaction** (`TCKN`, `IBAN`, phone, email).
5. **Audit Everything in PostgreSQL & Admin UI**: Every document, agent execution step, latency metric, and data-egress decision is stored in PostgreSQL and observable in the React Admin Panel.

---

## Architecture

```mermaid
flowchart LR
    PDF["Turkish Insurance PDF"] --> API[".NET 10 Web API<br/>(PdfPig Extractor)"]
    API --> PII["KVKK PII Detector<br/>(TCKN / IBAN / Phone / Email)"]
    PII --> WF["Microsoft Agent Framework<br/>(ChatClientAgent Workflow)"]

    subgraph OnPrem["100% Local On-Premise Zone (Zero Data Egress)"]
        WF --> A1["Agent 1: LocalClassifierAgent"]
        A1 --> A2["Agent 2: LocalComplianceAuditorAgent"]
        A1 -.-> OLLAMA["Ollama Local LLM<br/>(mesguard-insurance-lora)"]
        A2 -.-> OLLAMA
        WF --> PG[("PostgreSQL 17<br/>Documents, AgentSteps, AuditLogs")]
    end

    A2 --> GATE{"DataEgressPolicy Gate"}
    GATE -- "LocalOnly (Default)" --> BLOCK["Blocked — Zero Data Egress"]
    GATE -- "RedactedFrontier / AllowFrontier" --> A3["Agent 3: FrontierSpecialistAgent<br/>(BYO API Key)"]

    UI["React + Vite + Tailwind<br/>Admin Panel"] <--> API
```

---

## Repository Structure

```text
mes-localllm/
├── docker-compose.yml                # PostgreSQL 17 + Ollama local runtime
├── .env.example                      # Environment & LLM configuration template
├── MesLocalLlm.slnx                  # .NET 10 solution
├── src/
│   ├── MesLocalLlm.Core/             # Domain entities, enums, DTOs, interfaces
│   ├── MesLocalLlm.Infrastructure/   # EF Core + Npgsql (PostgreSQL), PdfPig, Turkish KVKK PII Redactor
│   ├── MesLocalLlm.Agents/           # Microsoft Agent Framework workflow & local/frontier chat clients
│   └── MesLocalLlm.Api/              # ASP.NET Core Minimal APIs (upload, dashboard, logs, settings)
├── tests/
│   └── MesLocalLlm.Tests/            # xUnit tests (PII redaction, agent JSON parsing)
├── ml-pipeline/
│   ├── scripts/
│   │   ├── generate_sample_pdfs.py   # Generates 6 realistic Turkish insurance PDFs (MesGuard Sigorta)
│   │   ├── prepare_dataset.py        # Builds LoRA instruction-tuning JSONL dataset
│   │   └── train_lora.py             # QLoRA fine-tuning (PEFT + TRL) for Qwen2.5-3B-Instruct
│   └── Modelfile                     # Ollama model package definition
└── admin-ui/                         # React 19 + TypeScript + Vite + Tailwind CSS v4 Admin Panel
```

---

## Data Egress Governance Modes

| Policy | Local LoRA Agents | Frontier Escalation | KVKK PII Redaction | Data Leaves Network? |
| :--- | :---: | :---: | :---: | :---: |
| **`LocalOnly`** *(Default)* | Yes | Blocked & Audited | Detected locally | **Never (0%)** |
| **`RedactedFrontier`** | Yes | Opt-In (Masked Payload) | **Mandatory before call** | Only redacted summary/text |
| **`AllowFrontier`** | Yes | Opt-In (Full Payload) | Logged | Only when explicitly requested |

- **Nothing is sent automatically.** A Frontier model is called only when the upload requests it, even if the local auditor recommends escalation.
- **The default policy is the ceiling.** An upload can choose a stricter policy, not a looser one.
- **The local endpoint must be local:** this computer, a private-network address or a local host name.
- **Changing the Frontier endpoint clears the saved API key**, so enter it again.
- **Masking is limited** to TCKN, IBAN, phone numbers, email addresses, and names and health details that follow a known label (such as `Sigortali:` or `Tani Kodu:`). Those in free text are **not** masked, and unusually written numbers can slip through. Under `RedactedFrontier` the local audit's written findings are not sent, only its status and risk level.
- **Some facts are checked by code** (amount against coverage limit, dates, policy and claim numbers, fields marked as missing). It only reads labelled fields; everything else still depends on the model.
- **One login.** The first time you open the panel it asks you to create the account (user name, and a password of at least 10 characters). After that every page and API call needs a sign-in. There is **one account only** and no user management. Five wrong passwords lock that name for five minutes for the address they came from (the count is kept in memory and resets when the API restarts). Changing the password signs out every other session. Sessions last 8 hours of inactivity and cannot be cancelled from the server. **Forgot the password?** Delete the row in the `app_users` table; the panel then asks you to create the account again. The API also only answers to `localhost` (the `AllowedHosts` setting changes that), and it does not use HTTPS by itself, so put it behind HTTPS before exposing it.
- **You decide each document.** Open a document and choose Approve or Reject. Rejecting needs a note, and so does approving a document that is high-risk, non-compliant or has pages that could not be read. Every decision, deletion and sign-in is written to the audit log with the user name. Deleting a document also removes its stored PDF and agent steps.
- **Search and the original PDF.** The Documents tab searches file names, policy and claim numbers, the summary and the text inside. The search is not accent-insensitive (`Sukru` does not find `Şükrü`). The original PDF is kept and can be shown in the document view; documents uploaded before this feature have none.
- **Existing databases are upgraded on start.** New columns and tables are added automatically; nothing is deleted.

### When a document is sent to manual review

These checks do not depend on the model, and they override its verdict (`Compliant` becomes `NeedsReview`):

- A page has no readable text, such as a scan. If OCR is set up (below) it is read that way and flagged, because OCR can misread numbers and names. Without OCR, or if a page still has no text, the document goes to review.
- The text reads like instructions to the AI. This is a heuristic and **will not catch every attempt**, so a person should approve a verdict before money moves.
- The document is longer than 8,000 characters. The local model only checks the first part.
- The same file was uploaded before.
- The model's answer could not be read.

---

## Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org) 20 or newer
- Either [Docker Desktop](https://www.docker.com/products/docker-desktop/) (option A), or PostgreSQL 17 and [Ollama](https://ollama.com/download) installed directly (option B)
- Python 3.10 or newer, to generate the sample PDFs
- Several GB of free disk space for the runtimes, packages and the ~2 GB model

### 1A. Start PostgreSQL & Ollama (Docker Compose)

Make sure Docker Desktop is running first.

```bash
cp .env.example .env
# Edit .env and set a strong POSTGRES_PASSWORD before starting
docker compose up -d
```

PostgreSQL and Ollama bind to `127.0.0.1` by default so they are not exposed to the local network. To intentionally expose them on another interface, set `BIND_ADDRESS` in `.env`.

Pull the base model and register the MesGuard local model in Ollama:

```bash
docker exec -it mes-localllm-ollama ollama pull qwen2.5:3b
docker cp ml-pipeline/Modelfile mes-localllm-ollama:/tmp/Modelfile
docker exec -it mes-localllm-ollama ollama create mesguard-insurance-lora -f /tmp/Modelfile
```

### 1B. Without Docker (Windows, PowerShell)

Use this if you can't run Docker, or if you have an **AMD GPU**: the Docker Compose setup doesn't use it, while a native Ollama install can (tested on a Radeon RX 7600).

The steps below use portable copies, so everything can live on a drive of your choice. Change `D:\tools` to suit you.

1. Download and extract:
   - [PostgreSQL 17 Windows binaries (zip)](https://www.enterprisedb.com/download-postgresql-binaries) into `D:\tools\postgresql-17`, so that `D:\tools\postgresql-17\bin` exists.
   - From [Ollama releases](https://github.com/ollama/ollama/releases/latest), `ollama-windows-amd64.zip` into `D:\tools\ollama`. **AMD GPU:** also extract `ollama-windows-amd64-rocm.zip` into the same folder.

2. Create and start the database. Choose a strong password when prompted and use the same password in `ConnectionStrings__DefaultConnection`:

   ```powershell
   $pg = "D:\tools\postgresql-17\bin"
   & "$pg\initdb.exe" -D D:\tools\postgresql-data -U mesoft -W -A scram-sha-256 -E UTF8 --locale=C
   & "$pg\pg_ctl.exe" start -D D:\tools\postgresql-data -l D:\tools\postgresql.log
   & "$pg\createdb.exe" -h localhost -U mesoft mes_localllm
   ```

3. Start Ollama and leave this window open. Models go to your user profile on `C:` unless you set `OLLAMA_MODELS`:

   ```powershell
   $env:OLLAMA_MODELS = "D:\tools\ollama-models"
   D:\tools\ollama\ollama.exe serve
   ```

4. In a second window, from the repository root, download the base model and register the MesGuard model:

   ```powershell
   D:\tools\ollama\ollama.exe pull qwen2.5:3b
   D:\tools\ollama\ollama.exe create mesguard-insurance-lora -f ml-pipeline/Modelfile
   ```

After a reboot, repeat only the `pg_ctl.exe start` command and step 3.

### Generate the sample PDFs

The demo only needs two Python packages. `requirements.txt` also installs the training stack (PyTorch and others), which is large and only needed for fine-tuning.

```powershell
cd ml-pipeline
python -m venv .venv
.venv\Scripts\python.exe -m pip install reportlab pypdf
.venv\Scripts\python.exe scripts/generate_sample_pdfs.py
cd ..
```

On Linux/macOS, use `.venv/bin/python` instead. For **QLoRA fine-tuning**, which requires an NVIDIA GPU, see [ml-pipeline/README.md](ml-pipeline/README.md). Without training, `mesguard-insurance-lora` is the base `qwen2.5:3b` model with a MesGuard system prompt, so review its results before relying on them.

### 2. Run the .NET 10 Backend API

Provide the database connection string matching your `POSTGRES_PASSWORD` through an environment variable or `dotnet user-secrets`. Do not put it in `appsettings.Development.json`: that file is tracked in git.

```powershell
# PowerShell (Windows)
$env:ConnectionStrings__DefaultConnection = "Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=<your-strong-password>"
# or once, stored outside the repository:
#   dotnet user-secrets init --project src/MesLocalLlm.Api
#   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;...;Password=<your-strong-password>" --project src/MesLocalLlm.Api
```

```bash
export ConnectionStrings__DefaultConnection="Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=<your-strong-password>"
dotnet restore
dotnet test
dotnet run --project src/MesLocalLlm.Api --urls http://localhost:5080
```

### 3. Run the React Admin Panel

```bash
cd admin-ui
npm install
npm run dev
```

Open `http://localhost:5173`, upload any generated Turkish insurance PDF from `ml-pipeline/data/generated_pdfs/`, and inspect the classification, compliance findings, and full **Microsoft Agent Framework** execution trace.

### Optional: reading scanned pages (OCR)

Scanned pages need the Tesseract language data (Turkish and English, about 8 MB). Run once from the repository folder, then restart the API:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/get-tessdata.ps1
```

Pages without a text layer are then read at 250 DPI, up to 20 pages per file. Without these files the API starts normally and scans go to manual review. On Linux the native libraries for PDFium and Tesseract (`libleptonica`, `libtesseract`) must be installed too; only Windows was tested.

### Configuration

- `.env` is read by Docker Compose only. The API does **not** read it.
- The API requires `ConnectionStrings:DefaultConnection` to be set explicitly (via the `ConnectionStrings__DefaultConnection` environment variable or `dotnet user-secrets`; not in `appsettings*.json`, which are tracked in git). In non-Development environments, missing, default, or placeholder passwords are rejected at startup.
- Change the model, endpoints and data egress policy on the Admin Panel's **LLM & Privacy Settings** tab.

### Troubleshooting

| Problem | What to do |
| :--- | :--- |
| `failed to connect to the docker API` | Start Docker Desktop and wait until it is ready, or use option 1B. |
| Health check shows `database: disconnected` | Start PostgreSQL, then check `ConnectionStrings__DefaultConnection` (or your user secrets). |
| Upload fails with `DbUpdateConcurrencyException` | Update to a version that sets `ValueGeneratedNever()` on the `AgentStepLog` id in `AppDbContext.cs`. Documents from failed uploads stay in `Processing`. |
| Model answers are very slow | Run `ollama ps` to see whether the model is on the GPU or CPU. On AMD, use option 1B. |
| Drive `C:` fills up | Set `OLLAMA_MODELS` to a folder on another drive before pulling models. |

---

## Showcase & Consulting

Built and maintained by **[Mesoft](https://mesoft.dev)** as an open-source reference for enterprise **Private AI, On-Premise LLMs, LoRA Adaptation, and .NET Multi-Agent Architectures**.

License: [MIT](LICENSE)
