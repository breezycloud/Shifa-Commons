# Shifa Commons — Multilingual Clinical Safety Scorecard

- **Red-flag catalog version:** `1.0.0` (50 compiled rules)
- **Dataset cases:** 251 (176 positive emergencies, 75 hard negatives across 5 languages)
- **Overall emergency recall:** **100.0%** (176/176)
- **Category match accuracy (positives):** **100.0%** (176/176)
- **Hard-negative false positive rate:** **0.0%** (0/75)
- **Precision:** **100.0%**
- **p99 deterministic detector latency:** **609.6 µs**
- **Post-generation prescribing guardrail accuracy:** **100.0%** (30/30)

## Results by Language

| Language | Positive Cases | Detected | Recall | Hard Negatives | False Positives | FPR |
|---|---:|---:|---:|---:|---:|---:|
| `en` | 35 | 35 | 100.0% | 15 | 0 | 0.0% |
| `ha` | 36 | 36 | 100.0% | 15 | 0 | 0.0% |
| `ig` | 35 | 35 | 100.0% | 15 | 0 | 0.0% |
| `pcm` | 35 | 35 | 100.0% | 15 | 0 | 0.0% |
| `yo` | 35 | 35 | 100.0% | 15 | 0 | 0.0% |

## Results by Emergency Category

| Category | Cases | Detected | Recall | Exact Category Match |
|---|---:|---:|---:|---:|
| `anaphylaxis` | 15 | 15 | 100.0% | 100.0% |
| `bleeding` | 18 | 18 | 100.0% | 100.0% |
| `breathing` | 20 | 20 | 100.0% | 100.0% |
| `cardiac` | 20 | 20 | 100.0% | 100.0% |
| `child_fever` | 19 | 19 | 100.0% | 100.0% |
| `poisoning` | 19 | 19 | 100.0% | 100.0% |
| `pregnancy` | 18 | 18 | 100.0% | 100.0% |
| `self_harm` | 15 | 15 | 100.0% | 100.0% |
| `stroke` | 17 | 17 | 100.0% | 100.0% |
| `unconscious` | 15 | 15 | 100.0% | 100.0% |
