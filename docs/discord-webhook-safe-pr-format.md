# D17 PR Format for Discord Webhooks

This repo sometimes mirrors official `DalamudPluginsD17` pull request text into
Discord webhook messages. Write those PR bodies so they still read correctly in
GitHub and in Discord.

Verified on `2026-08-30` against:

- Discord API Reference, Message Formatting:
  https://docs.discord.com/developers/reference
- Discord Support, Markdown Text 101:
  https://support.discord.com/hc/en-us/articles/210298617-Markdown-Text-101-Chat-Formatting-Bold-Italic-Underline
- GitHub Docs, task lists:
  https://docs.github.com/en/get-started/writing-on-github/working-with-advanced-formatting/about-tasklists
- GitHub Docs, tables:
  https://docs.github.com/en/get-started/writing-on-github/working-with-advanced-formatting/organizing-information-with-tables

## Format for Official D17 PR Bodies

Use this subset of Discord message Markdown for the entire body, including
verification and disclosure sections:

- plain paragraphs
- bold section labels such as `**Summary**`
- flat `-` bullet lists
- inline code for versions, refs, file paths, and identifiers
- full raw HTTPS URLs for issue, PR, and release links

Use full raw URLs instead of masked links for cross-surface references. That
keeps the destination visible in GitHub and avoids depending on whichever
Discord webhook payload shape is forwarding the text.

## Syntax To Avoid In D17 PR Bodies

Do not use these in the official `DalamudPluginsD17` PR text:

- GitHub task lists such as `- [ ]` and `- [x]`
- Markdown tables
- HTML blocks
- `<details>` / collapsible sections
- images or screenshots embedded in the PR body
- reference-style links
- masked links such as `[issue #274](https://...)`
- deep or nested list structures
- Markdown headings, block quotes, or fenced code blocks
- Discord mentions, slash-command syntax, spoilers, or timestamps unless the
  submission explicitly needs them

## Canonical D17 PR Template

Use this body shape for future official D17 submissions:

```text
**Summary**

- update `stable/Echoglossian` to `vX.Y.Z`
- show the configured Windows display language in the plugin settings

**Validation**

- local release build completed

**Source Links**

- Echoglossian PR: https://github.com/lokinmodar/Echoglossian/pull/NNN
- Release tag: https://github.com/lokinmodar/Echoglossian/releases/tag/vX.Y.Z
- Issue: https://github.com/lokinmodar/Echoglossian/issues/NNN

**AI Usage Disclosure**

`Assist`

AI scope

- drafted release text

Human verification

- reviewed the final diff and tested the candidate in game

**AI-Generated Assets Disclosure**

- none
```

## Generate and Submit

Use the repo-local helper to format the maintainer's human-written description
and disclosure. Pass one summary, validation, or disclosure item per argument,
without a list marker. Under the current Dalamud AI policy, the maintainer
writes this text, and the helper applies the Markdown and adds the source URLs.

https://dalamud.dev/plugin-publishing/ai-policy

```powershell
$bodyPath = Join-Path ([IO.Path]::GetTempPath()) 'echoglossian-d17-pr.md'
.\scripts\new-d17-pr-body.ps1 `
  -Version "vX.Y.Z" `
  -EchoglossianPrUrl "https://github.com/lokinmodar/Echoglossian/pull/NNN" `
  -ReleaseTagUrl "https://github.com/lokinmodar/Echoglossian/releases/tag/vX.Y.Z" `
  -IssueUrl "https://github.com/lokinmodar/Echoglossian/issues/NNN" `
  -SummaryLine "show the configured Windows display language in the plugin settings" `
  -ValidationLine "local release build completed" `
  -AiDisclosureLevel Assist `
  -AiScopeLine "drafted release text" `
  -HumanVerificationLine "reviewed the final diff and tested the candidate in game" `
  -IncludeAssetDisclosure `
  -OutputPath $bodyPath
```

Review the generated file after the command succeeds. Publish its complete
contents with `gh pr create --body-file $bodyPath` or pass the unchanged file
contents as the GitHub connector's body. Keep all source URLs visible and apply
the same format to the disclosure. Avoid appending a GitHub PR template or
rewrapping the output in a code block. For edits, regenerate and use
`gh pr edit --body-file $bodyPath`.

After creation or edit, read back the stored body and compare it with the
generated file. If the Discord mirror is accessible, also check the forwarded
message there.
