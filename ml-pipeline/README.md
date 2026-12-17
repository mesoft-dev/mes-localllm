# MesGuard Insurance LoRA Fine-Tuning Pipeline

This directory contains the reproducible Python pipeline for:
1. Generating synthetic Turkish insurance PDF documents (**MesGuard Sigorta A.S.**)
2. Creating instruction-tuning datasets (`train.jsonl` / `eval.jsonl`)
3. Fine-tuning a compact open-weight model (`Qwen/Qwen2.5-3B-Instruct`) with **QLoRA (PEFT + TRL)**
4. Serving the resulting model 100% locally via **Ollama** (zero data egress)

## Quick Start

> `requirements.txt` installs the full training stack, which is several GB. To only generate the sample PDFs, `pip install reportlab pypdf` is enough (see the [main README](../README.md#generate-the-sample-pdfs)).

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
# Note: the Modelfile uses the base qwen2.5:3b model. Loading the trained adapter
# (merge and GGUF export, then point FROM at the file) is not automated yet.
ollama create mesguard-insurance-lora -f Modelfile

# 5. Generate S1/S2/S3 multi-sector demo PDFs (Insurance, Manufacturing QC, Logistics)
python scripts/generate_scenario_demo_pdfs.py

# 6. Generate T3 independent holdout benchmarks (120 insurance + 12 QC + 12 logistics)
python scripts/generate_eval_benchmark.py

# 7. Compare Base vs LoRA local models under identical decoding settings (or --offline-dry-run)
python scripts/evaluate_models.py --base-model qwen2.5:3b --lora-model mesguard-insurance-lora
```
