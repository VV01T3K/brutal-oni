# Agent notes

- Slow tests go through potluck (the `potluck` skill): commit, then run
  `cook potluck -- './scripts/setup-linux.sh && ./scripts/build-all.sh'` in the
  background, or hand the commit to the taster if there is one. It tests a
  clean checkout, so it fetches `vendor/` itself and builds without the PGO profile.
- In-game benchmarks go through potluck too, as a round of their own:
  `cook potluck --alone -- 'bash <script>'`. The round's checkout has no `saves/`
  or built `vendor/`, so the script uses absolute paths into the owner's
  checkout. Potluck only holds back other rounds, so have the script wait for a
  low load, and interleave old and new runs.
