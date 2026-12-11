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

---

## Quick Start

### 1. Start PostgreSQL & Ollama (Docker Compose)

```bash
cp .env.example .env
docker compose up -d
```

Pull the base model and register the MesGuard local model in Ollama:

```bash
docker exec -it mes-localllm-ollama ollama pull qwen2.5:3b
docker cp ml-pipeline/Modelfile mes-localllm-ollama:/tmp/Modelfile
docker exec -it mes-localllm-ollama ollama create mesguard-insurance-lora -f /tmp/Modelfile
```

*(Optional)* To run the full **QLoRA fine-tuning pipeline** and generate the 6 Turkish sample PDFs, see [ml-pipeline/README.md](ml-pipeline/README.md).

### 2. Run the .NET 10 Backend API

```bash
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

---

## Showcase & Consulting

Built and maintained by **[Mesoft](https://mesoft.dev)** as an open-source reference for enterprise **Private AI, On-Premise LLMs, LoRA Adaptation, and .NET Multi-Agent Architectures**.

License: [MIT](LICENSE)
