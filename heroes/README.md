# Skirmish chapter selection

The two private cards are lobby-only. Registration and withdrawal are paired. They are not inserted into the shared Space Marine HQ. A confirmed offline human choice is translated by SkirmishChapter into its corresponding original battle hero with a new list. The native commander condition, strategy, HQ and revival paths remain in use.

The original faction menu, non-selected sides, unrelated localization, original unit identifiers and game-wide data must remain untouched. ChapterPortraits is an optional local presentation layer. Never include personal art in the redistribution package. Missing or ambiguous artwork keeps the existing dropdown sprites. Temporary selection changes retain a verified frame only under the same local binding. The canvas pre-render handler is detached on scope loss; the original asset and widget dimensions are not edited.

The abilities module accepts only the selected local, idle commander. It requires matching unit and model generations, owner, state and data identities and matching lookups in the main and typed ability systems. It must not dereference optional ECS handles. The capability is optional; a failed check must keep native timing. See tests/Run.ps1 (managed fixtures) and tests/VerifyHeroes.ps1 (metadata only).
