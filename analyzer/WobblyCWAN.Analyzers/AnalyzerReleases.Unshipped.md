; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
CWAN001 | GamePass | Warning | Harmony patch on a method with a small struct argument
CWAN002 | GamePass | Warning | Transpiler, or a patch on a generic method
CWAN003 | GamePass | Warning | Reference to a game field, or a write into a struct field
CWAN004 | GamePass | Warning | Game delegate with a struct parameter
CWAN005 | GamePass | Warning | Type test or cast to a game interface
CWAN006 | GamePass | Warning | Game field looked up by name
