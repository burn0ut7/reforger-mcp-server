# Enforce Script conventions

Use installed declarations and callers for current signatures and integration. These authoring conventions apply to Enforce, including generated scripts; C# and Java retain their own conventions.

## Formatting

- Actual tabs, displayed as four spaces; Allman block braces.
- Spaces around binary operators and inheritance/`foreach` colons, after commas and control keywords: `if (ready)`, `for (int i; i < count; i++)`. Calls: `UpdateState(value)`.
- Method separator: `//` followed by 96 hyphens. Use `//!` documentation where the contract needs explanation.
- Constructor parentheses: `new TAG_Request()`. Empty arrays may use `{}`.
- One statement per line except `for` headers; guard returns on their own indented lines. Simple unbraced guards are fine; brace multi-statement or ambiguous branches.
- Blank lines between logical steps, no trailing whitespace; split long expressions naturally. Check formatter support for Enforce before applying it.

## Names and structure

| Element | Convention |
|---|---|
| Class/file | Existing creator tag + PascalCase: `TAG_SupplyBudget.c`; reserve `SCR_` for Bohemia. |
| Component/entity | Suffix `Component` / `Entity`. |
| Enum/value | `TAG_ESupplyState` / `AVAILABLE`. |
| Method | Descriptive PascalCase. |
| Local/parameter | Descriptive camelCase. |
| Instance/static field | `m_` / `s_`, type prefix, PascalCase. |
| Constant | `MAX_SUPPLY_COUNT`, no member/type prefix. |

Type prefixes: `b` bool, `i` int, `f` float, `s` string/ResourceName/LocalizedString, `e` enum, `v` vector, `a` array/Curve, `m` map. Objects, typename, set and Color have no extra type letter. Necessary globals use `g_` and a creator tag.

Tag new members in `modded class`; preserve inherited names/signatures and serialized, RPC, reflection and public contracts. Coordinate consumer changes for intentional renames.

Prefer protected implementation details. Group attributed fields, other instance fields, static fields, then constants; within each, public/protected/private. Method order: general methods, EOnFrame, EOnInit, constructor, destructor where present. Avoid empty lifecycle scaffolding.

Prefer one main class/enum per file; small companion classes may share it. Use the owning script module—gameplay and Workbench extensions have different homes.

## Array values in expressions

Seen in 1.9.0.42, without an error or warning: if `a[i]` is read and a function called later in the same expression loops over an array of the same element type, the value becomes the last element that function read. `a[i] + F()`, `a.Get(i) + F()` and `objects[i].m_fValue + F()` fail, and `objects[i].Method(F())` runs on the wrong object. `F() + a[i]`, `a[i] = F()` and `Take(a[i], F())` were fine. Store the value or the call's result in a variable first.

## Readability check

Inspect the saved output, including generated scripts: formatting, names, module placement, clear control flow and comments explaining non-obvious intent. Keep scope narrow and extract meaningful repeated behavior. Preserve evaluation order, side effects, reference strength, lifecycle/event masks and authority during style edits. Note compatibility exceptions. Initiate [script checks](script-checks.md) after coherent saved changes. Verify the final revision with normal MCP Reload in the [authoring Workbench](workbench-workflow.md#compile-and-test) and exercise changed behavior in Play.
