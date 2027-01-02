# Business glossary findings (2027-01-01)

Built: `glossary/business-rules.json` (9 rules) plus the user's own `%LOCALAPPDATA%\SqlLens\glossary.json`. A rule is added
right before the question, for both models, only when the question uses the term. Rules are checked against the catalog.
Revenue, cross-sectional and after-hours are **invented definitions** for the test database.

## Why it was needed
"Final reports means RPT_STAT IN ('F','A')" was already in the prompt as a column comment, and 3B ignored it (Q13, Q30).
The same rule next to the question fixes both, 4 of 4 runs.

## Results (2 runs per question, commits bed6686 and c1a67a1)
Only questions that use a term are counted: for all others the prompt is identical with and without the glossary (tested).

| Questions | 3B without | 3B with | 3B then 7B, without | 3B then 7B, with |
|---|---|---|---|---|
| New, written after the last rule change (Q201-213) | 3/26 | 14/26 | 7/26 | **18/26** |
| Same, without the invented terms (Q208, 209, 211, 213) | 3/18 | 8/18 | 7/18 | **12/18** |
| Golden questions that use a term (11, 13, 27, 28, 30) | 4/10 | 8/10 | 6/10 | 10/10 |

- Without a definition the invented terms cannot be answered, so the second row is the fairer measure.
- "3B then 7B" is computed: 3B runs with no valid SQL or a database error are replaced by 7B's answer (7B gets examples).
  Golden "without" uses the P5 run, where only Q13 and Q30 failed.
- Golden set: with Q13 and Q30 fixed, the P5 score of 56/60 would become 60/60. This combines separate runs; the full set was not rerun.
- 3B median time did not rise (7.9 s without, 7.2 s with, round 1).

## Rules that misfired
Round 1 (Q101-124) broke three questions, so the rules were changed and Q101-124 no longer count as unseen:
- "Turnaround target" alone matched a question that only asked for the target (Q121). It now needs met, missed or within,
  and names the study as the source of the priority (also fixed Q107).
- The term "report signed in a period" went with broken relative dates (Q105). It is now "report signed".
- Q111's wording was ambiguous ("by post date") and was corrected.

After that, no filter leaked into the trap questions (Q122-124, 212, 213).

## Still wrong
- Q205: with the rule 3B writes valid but wrong SQL; without it 3B fails and 7B answers correctly. Like examples (P5), a rule
  can hide a failure from the fallback.
- Q207 (average includes zeros) and Q210 (writes 'OPEN' instead of the codes): silent 3B errors.
- Q116, Q208: 7B uses the procedure description instead of the code. The totals may be right, but the row does not match the reference.
- Q102 (second quarter): date arithmetic, right once in two runs.
