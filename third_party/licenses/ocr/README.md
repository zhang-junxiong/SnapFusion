# Offline OCR redistribution evidence

Audited 2026-11-07 before adding the selected packages. Distribute this entire directory with SnapFusion builds containing the OCR worker. The full Apache-2.0 license and the two upstream THIRD-PARTY-NOTICES are unmodified copies. No commercial application was inspected, decompiled or reverse engineered.

| Exact package | Bytes in downloaded nupkg | License | Source revision |
|---|---:|---|---|
| Sdcb.SimdPaddleOCR 2.0.0 | 917,021 | Apache-2.0 | `697208399240f21ec8ff28218fc8cd2c4dbbe0ee` |
| Sdcb.SimdPaddleOCR.ModelProvider 1.0.0 | 33,681 | Apache-2.0 | `315e4fff4466260fd8f09cd4d53a70ec3b63f65c` |
| Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny 1.0.0 | 5,752,019 | Apache-2.0 | `315e4fff4466260fd8f09cd4d53a70ec3b63f65c` |
| Sdcb.SimdPaddleOCR.Models.TextLineOrientation 1.0.0 | 961,574 | Apache-2.0 | `315e4fff4466260fd8f09cd4d53a70ec3b63f65c` |

`package-evidence.json` records SHA-256 archive fingerprints. The exact package nuspecs identify these commits and licenses; no separate full LICENSE/NOTICE was included in those archives. The matching public source license and notices therefore ship here explicitly. `license-source-evidence.json` identifies the downloaded original URLs and hashes (its `.cs.txt` and model asset references are audit artifacts, not additional distributed source files). `poc-restored-graph.json` records the independent .NET 10 Windows PoC restore: precisely these four packages, no native inference package. The product restore is separately recorded in `src/SnapFusion.Ocr/packages.lock.json` when built. NuGet archive signatures were not independently verified; these hashes are fingerprints, not a signature-verification claim.

For the selected .NET 10 target, core depends only on ModelProvider. ChineseV6Tiny depends on ModelProvider and TextLineOrientation; TextLineOrientation depends on ModelProvider. The netstandard2.0 compatibility dependencies of core are not selected. There is no ONNX Runtime, Paddle native inference, OpenCV, SkiaSharp, ImageSharp or VC++ redistributable in this graph. Upstream example dependencies mentioned in the preserved notice are not copied or referenced. Optional upstream GPU backends are unused: SnapFusion explicitly selects CPU for all three stages. Its input is an in-memory BGRA buffer; it never asks a model provider to download or extract resources.

The included official PaddlePaddle model cards declare Apache-2.0; their metadata files pin the repository revisions. Attribution is retained in the upstream notices: Copyright (c) 2016 PaddlePaddle Authors. The embedded model/dictionary assets are upstream Sdcb adaptations of these distributions, not SnapFusion conversions:

| Embedded resource | SHA-256 actually read through public model resource API | Provenance qualification |
|---|---|---|
| Detection ONNX | `193BAB7A04FCA699A6C82E6ABB5B81BDB28177F0ABD4062552B04908DAFB19F8` | Byte-identical to fixed Sdcb source and official tiny detector at revision `2ba1506c0380b8f0b03dd142459aac66d4421f6c` |
| Recognition ONNX | `9EF676D6ED3C88256A2D92C640C44F25B0C40947E111B14B8BE8F594091563E6` | Byte-identical to fixed Sdcb source and official tiny recognizer at revision `2612ab37152ae0a677521bae4e1e3d4fb4cf7c30` |
| Text-line orientation ONNX | `DD8B2B61983D76AB230A58DA9E0E0E84956B71C3877F2CE6E438FE22D74D2CF2` | Byte-identical to fixed Sdcb source, 1,018,940 bytes. Official current Paddle asset is 1,019,454 bytes with a different hash. Redistribution provenance relies on Sdcb's explicit Apache-2.0 derived-model notice; this is not claimed as an identical official binary. |
| Character dictionary | `5911341B8D8BDEF3924E1AB7C85094F09CF05107D9983476A10C0EE57DAC1D82` | Canonicalizing CRLF to LF produces `46E1B34EF45684CB46D75AC76D355341FE7F0A2C38D6EE02E63AE6B3878019FC`, exactly matching fixed Sdcb source. Paddle model metadata contains the corresponding 6,904-character dictionary; a whitespace-entry adaptation is disclosed in the audit. |

Official origins:

- https://www.nuget.org/packages/Sdcb.SimdPaddleOCR/2.0.0
- https://www.nuget.org/packages/Sdcb.SimdPaddleOCR.ModelProvider/1.0.0
- https://www.nuget.org/packages/Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny/1.0.0
- https://www.nuget.org/packages/Sdcb.SimdPaddleOCR.Models.TextLineOrientation/1.0.0
- https://github.com/sdcb/SimdPaddleOCR/tree/697208399240f21ec8ff28218fc8cd2c4dbbe0ee
- https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx
- https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_rec_onnx
- https://huggingface.co/PaddlePaddle/PP-LCNet_x0_25_textline_ori_onnx
