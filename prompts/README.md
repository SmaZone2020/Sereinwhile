# Prompt library v0.3
Runtime uses only English `prompt.en.md`. Each module has a Chinese reference, manifest, hash, variables and test notes. Structured modules additionally have draft JSON Schema and positive/negative fixtures. User-facing responses may use the user's language; technical keys and enum values remain English. Chinese translation never loaded as runtime instructions. Core, persona, worker, activity and untrusted data are separate layers; host enforces permissions/budget, not prompt alone. Version/hash/rollback and semantic validation required. Model behavioral tests not run.

| Module | English | 中文 | Output |
|---|---|---|---|
| core.constitution | [EN](core/constitution/prompt.en.md) | [中文](core/constitution/prompt.zh-CN.md) | instruction-layer |
| cognition.subconscious | [EN](cognition/subconscious/prompt.en.md) | [中文](cognition/subconscious/prompt.zh-CN.md) | structured |
| cognition.consciousness | [EN](cognition/consciousness/prompt.en.md) | [中文](cognition/consciousness/prompt.zh-CN.md) | instruction-layer |
| cognition.dreaming | [EN](cognition/dreaming/prompt.en.md) | [中文](cognition/dreaming/prompt.zh-CN.md) | instruction-layer |
| cognition.execution | [EN](cognition/execution/prompt.en.md) | [中文](cognition/execution/prompt.zh-CN.md) | structured |
| operations.decision | [EN](operations/decision/prompt.en.md) | [中文](operations/decision/prompt.zh-CN.md) | structured |
| operations.motivation | [EN](operations/motivation/prompt.en.md) | [中文](operations/motivation/prompt.zh-CN.md) | structured |
| operations.exploration | [EN](operations/exploration/prompt.en.md) | [中文](operations/exploration/prompt.zh-CN.md) | structured |
| operations.communication | [EN](operations/communication/prompt.en.md) | [中文](operations/communication/prompt.zh-CN.md) | structured |
| operations.memory | [EN](operations/memory/prompt.en.md) | [中文](operations/memory/prompt.zh-CN.md) | structured |
| operations.compression | [EN](operations/compression/prompt.en.md) | [中文](operations/compression/prompt.zh-CN.md) | structured |
| operations.reflection | [EN](operations/reflection/prompt.en.md) | [中文](operations/reflection/prompt.zh-CN.md) | structured |
| profile.lvy-ma | [EN](profiles/lvy-ma/prompt.en.md) | [中文](profiles/lvy-ma/prompt.zh-CN.md) | instruction-layer |

See [Prompt engineering](../docs/engineering/PROMPT_GUIDE.md).
