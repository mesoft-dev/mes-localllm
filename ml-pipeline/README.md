# MesGuard Insurance LoRA Fine-Tuning Pipeline

This directory contains the reproducible Python pipeline for:
1. Generating synthetic Turkish insurance PDF documents (**MesGuard Sigorta A.S.**)
2. Creating instruction-tuning datasets (`train.jsonl` / `eval.jsonl`)
3. Fine-tuning a compact open-weight model (`Qwen/Qwen2.5-3B-Instruct`) with **QLoRA (PEFT + TRL)**
4. Serving the resulting model 100% locally via **Ollama** (zero data egress)

## Quick Start

```bash
cd ml-pipeline
python -m venv .venv
# Windows: .venv\Scripts\activate | Linux/macOS: source .venv/bin/activate
pip install -r requirements.txt

# 1. Generate 6 sample Turkish insurance PDFs
python scripts/generate_sample_pdfs.py

# 2. Generate LoRA instruction dataset
python scripts/prepare_dataset.py

# 3. (Optional - requires NVIDIA GPU) Run QLoRA fine-tuning
python scripts/train_lora.py --base-model Qwen/Qwen2.5-3B-Instruct --epochs 3

# 4. Register the local model in Ollama
ollama create mesguard-insurance-lora -f Modelfile
```
