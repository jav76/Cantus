## SonarQube Quality Report

- **Project**: `Cantus`
- **Quality Gate**: **ERROR**
- **Generated (UTC)**: `2026-12-02T22:41:08Z`
- **Repository**: https://github.com/jav76/Cantus
- **Public Dashboard**: https://jav76.github.io/Cantus/

| Metric | Value |
| :--- | :--- |
| Quality Gate | ERROR |
| Reliability Rating / Issues | D (1) |
| Security Rating / Issues | A (0) |
| Maintainability Rating / Issues | A (3011) |
| Coverage | 74.5% |
| Duplicated Lines | 0.3% |
| Lines of Code (NCLOC) | 41.1k |
| Technical Debt | 36min |
| Open Issues (total) | 3012 |
| Open Security Hotspots | 0 |
| SARIF Exported Findings | 0 |

### Quality Gate Conditions

| Metric | Status | Actual | Threshold |
| :--- | :--- | :--- | :--- |
| `new_coverage` | OK | 73.5 | LT 50 |
| `new_duplicated_lines_density` | OK | 0.02613 | GT 5 |
| `new_software_quality_reliability_rating` | ERROR | 4 | GT 2 |
| `new_software_quality_security_rating` | OK | 1 | GT 2 |

### Top Findings (Major / MEDIUM+ and Open Hotspots)

| Kind | Severity | Rule | Location | Message |
| :--- | :--- | :--- | :--- | :--- |
| Issue | CRITICAL/HIGH | `csharpsquid:S4275` | `src/Cantus.Client/Cantus.Client/ViewModels/LyricsViewModel.cs:376` | Refactor this getter so that it actually refers to the field '_isLyricsShown'. |
