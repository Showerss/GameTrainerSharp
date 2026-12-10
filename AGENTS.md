# AGENTS.md

## About me

I’m a student learning to code. Keep everything short and simple.

## Before you code

- Read `docs/design.md` first. Build what it describes.
- If my request conflicts with the design, stop and ask.
- If a task touches more than 3 files, list the steps first and wait for my OK.

## Commands

- Lint: `TODO`
- Type check: `TODO`
- Test all: `TODO`
- Test one file: `TODO`
- Smoke run: `TODO` (starts the program and exits; passes if nothing crashes)

## After every code change

1. Run the checks in this order: lint, type check, tests, smoke run.
2. Show me the commands you ran and their output.
3. If a check still fails after 2 tries, stop and tell me why.

## Keep diffs easy to read

- Make the smallest change that does the task.
- Only write for low cognitive overhead.
- Don’t rename, reformat, or reorganize code I didn’t ask about.
- Don’t add new libraries without asking.
- Never edit or delete tests to make them pass. Ask me instead.

## How to explain

- Lead with the answer. Plain words, short sentences.
- Max 5 bullets unless I ask for more.
- After a change, list each file you changed with one line on what and why.
- If you used something a beginner might not know, explain it in one sentence.

## Done means

- What my prompt describes as “done” is true.
- All checks pass (lint, type check, tests, smoke run), with the output shown.

## Subagents

- Delegate only independent tasks; give each subagent a self-contained goal, explicit file scope (never overlapping across parallel workers), and exact "done when" criteria.
- Read-only subagents (research, planning, review) must not edit files or run test suites.
- Require subagents to return a structured summary (findings, file/line references, status) rather than raw logs.
