# Git and AI-collaboration rules

## Git
- Small commits, one idea each. Conventional style: `feat:`, `fix:`, `test:`, `docs:`, `chore:`, `refactor:`.
- Work on feature branches, merge via PR (even solo) so history reads like a team project.
- Never commit secrets, `.claude/settings.local.json`, or `bin/`/`obj/`.
- Only commit when the user asks.

## AI collaboration (graded by the assessment)
- After each working session (or any notable decision, correction or verification), **append an entry to `.claude/vibe-coding.log`** using its template (part D): what was asked, what AI produced, **what was wrong or changed**, how it was verified. Add new verification techniques to part B and presentation ideas to part C.
- `.claude/vibe-coding.log` is the raw log; before submission, curate the best entries into `docs/ai-notes.md` and the README *AI Collaboration Narrative*.
- When the user asks how to present or demo their AI workflow, answer from `.claude/vibe-coding.log`.
- Record real corrections only. Never invent examples.
- Prefer explaining a design choice in `docs/adr/` (3–4 short ADRs) over long chat history.
- When generating code, state assumptions and trade-offs so the user can explain them in a review.

## Documentation
- Every feature has a spec in `spec/` (see `spec/README.md`).
- If code and `docs/HLD.md` diverge, update the HLD (section 12 "Build status") in the same change.
