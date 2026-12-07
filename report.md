## SonarQube Quality Report

- **Project**: `Cantus`
- **Quality Gate**: **OK**
- **Generated (UTC)**: `2026-12-07T23:18:28Z`
- **Repository**: https://github.com/jav76/Cantus
- **Public Dashboard**: https://jav76.github.io/Cantus/

| Metric | Value |
| :--- | :--- |
| Quality Gate | OK |
| Reliability Rating / Issues | A (0) |
| Security Rating / Issues | A (0) |
| Maintainability Rating / Issues | A (3224) |
| Coverage | 67.3% |
| Duplicated Lines | 0.4% |
| Lines of Code (NCLOC) | 47.7k |
| Technical Debt | 4h11min |
| Open Issues (total) | 3224 |
| Open Security Hotspots | 0 |
| SARIF Exported Findings | 0 |

### Quality Gate Conditions

| Metric | Status | Actual | Threshold |
| :--- | :--- | :--- | :--- |
| `new_coverage` | OK | 57.7 | LT 50 |
| `new_duplicated_lines_density` | OK | 0.12315 | GT 5 |
| `new_software_quality_reliability_rating` | OK | 1 | GT 2 |
| `new_software_quality_security_rating` | OK | 1 | GT 2 |

### Top Findings (Major / MEDIUM+ and Open Hotspots)

| Kind | Severity | Rule | Location | Message |
| :--- | :--- | :--- | :--- | :--- |
| Issue | CRITICAL/HIGH | `csharpsquid:S4487` | `src/Cantus.Client/Cantus.Client/ViewModels/VisualizerQualityGovernor.cs:98` | Remove this unread private field '_isDisplay' or refactor the code to use its value. |
| Issue | CRITICAL/HIGH | `csharpsquid:S927` | `src/Cantus.Client/Cantus.Client/Views/Visualizer/VisualizerDrawable.Skia.cs:140` | Rename parameter 'liveCanvas' to 'canvas' to match the base class declaration. |
| Issue | CRITICAL/HIGH | `javascript:S3776` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:547` | Refactor this function to reduce its Cognitive Complexity from 26 to the 15 allowed. |
| Issue | CRITICAL/HIGH | `javascript:S3776` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:591` | Refactor this function to reduce its Cognitive Complexity from 19 to the 15 allowed. |
| Issue | CRITICAL/HIGH | `javascript:S3776` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:856` | Refactor this function to reduce its Cognitive Complexity from 29 to the 15 allowed. |
| Issue | CRITICAL/HIGH | `javascript:S3776` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:960` | Refactor this function to reduce its Cognitive Complexity from 27 to the 15 allowed. |
| Issue | CRITICAL/HIGH | `javascript:S3776` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:1170` | Refactor this function to reduce its Cognitive Complexity from 18 to the 15 allowed. |
| Issue | CRITICAL/HIGH | `javascript:S3776` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:1311` | Refactor this function to reduce its Cognitive Complexity from 22 to the 15 allowed. |
| Issue | MAJOR/MEDIUM | `csharpsquid:S3776` | `src/Cantus.Client/Cantus.Client/ViewModels/VisualizerQualityGovernor.cs:466` | Refactor this method to reduce its Cognitive Complexity from 27 to the 25 allowed. |
| Issue | MAJOR/MEDIUM | `csharpsquid:S3776` | `src/Cantus.Client/Cantus.Client/ViewModels/VisualizerViewModel.cs:598` | Refactor this method to reduce its Cognitive Complexity from 29 to the 25 allowed. |
| Issue | MAJOR/MEDIUM | `javascript:S107` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:856` | Function 'appendPathRibbon' has too many parameters (14). Maximum allowed is 7. |
| Issue | MAJOR/MEDIUM | `javascript:S107` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:960` | Function 'drawLayerPrimitives' has too many parameters (10). Maximum allowed is 7. |
| Issue | MAJOR/MEDIUM | `javascript:S1854` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:19` | The value assigned to "SHAPE_RING" is never read. Use it or remove this assignment. |
| Issue | MAJOR/MEDIUM | `javascript:S1854` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:20` | The value assigned to "SHAPE_ARC" is never read. Use it or remove this assignment. |
| Issue | MAJOR/MEDIUM | `javascript:S3358` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:1272` | Extract this nested ternary operation into an independent statement. |
| Issue | MAJOR/MEDIUM | `javascript:S6661` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:1227` | Use an object spread instead of `Object.assign` eg: `{ ...foo }`. |
| Issue | MAJOR/MEDIUM | `javascript:S6661` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:1230` | Use an object spread instead of `Object.assign` eg: `{ ...foo }`. |
| Issue | MAJOR/MEDIUM | `javascript:S6661` | `src/Cantus.Client/Cantus.Client/WasmScripts/visualizer-webgl.js:1233` | Use an object spread instead of `Object.assign` eg: `{ ...foo }`. |
