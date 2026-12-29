# Antigravity quota candidate (not enabled)

This independent backend is deliberately not wired into the AI Usage registry,
settings, or foreground/background collectors. Existing placeholder, Codex
and Claude behavior is unchanged. No CLI binary was installed, invoked or
inspected and no account, token, browser, profile or credential store was
accessed for this implementation.

## Future developer contract

- AntigravityUsageProvider starts Disabled. Enable(approvedTrust) is explicit
  opt-in; it validates configuration but never itself launches a process.
  Only a manually requested RefreshAsync may query. Enable(null) cancels
  and clears; reconfiguration invalidates pending publication. Dispose
  cancels; no scheduler or visibility hook exists.
- AntigravityCliTrust contains the exact user-selected local absolute
  canonical agy.exe path, exact stable version >=1.5.28, approved SHA256, and
  VerifiedNoninteractive. The last flag is not an ordinary "Enable" checkbox:
  before enabling a real runner, confirm the official CLI binary's behavior
  in an isolated test profile for signed-in, signed-out, revoked and expired
  authentication, no prompts/browser/server start or model turns, using the
  exact binary/version/hash. This has NOT been verified here, so no deployed
  approval is generated. A version/hash change must invalidate the approval.
  Never discover credentials or choose PATH/project-config binaries.
- The production candidate pins the explicitly approved local fixed-drive
  executable for read sharing through the session, refuses reparse/remote
  paths, runs without shell in its own empty temporary working directory,
  redirects and immediately closes stdin, discards login-status stdout and
  all stderr, counts combined output (max 256 KiB/session), limits manual
  refresh (10 seconds, plus bounded owned-child termination wait), serializes
  child starts process-wide and poisons later runs if termination is uncertain.
  Only documented --version, login --status, usage --json are allowed,
  in that order; no login prompt, install, update, private API, credential
  access, prompt/session command, automatic retry or polling.
- Refresh requests are single-flight with a two-minute cooldown on manual
  requests. NotInstalled, RequiresVerification, NotSignedIn, UnsupportedVersion,
  NoQuota, Unavailable, Stale and Ready are distinct. A failed quota fetch
  after successful auth may retain last-observed **stale** values only in RAM
  with original Updated; logout, identity-uncertain auth failure, path/version
  change and opt-out clear them. The documented output has no verified account
  identity; no persisted snapshot, account pooling, label guessed from email,
  or inference from unrelated provider quotas. Snapshot() also marks aged or
  elapsed-reset values stale without replenishing them.
- Display AntigravityUsageSnapshot.Groups (not existing Codex windows).
  Each group and bucket comes from command.data.groups[].buckets[]. Stable
  IDs/labels and window type are preserved; RemainingPercent is exact decimal
  from remaining_fraction in [0,1], RemainingCount is separate, never
  converted to percent. Disabled or a matching exhausted weekly group
  suppresses apparent 5h availability; BlockedUntil is only a labelled
  weekly block, never an invented reset. Reset is optional RFC3339 with
  offset or absent; epoch means unknown. Reject malformed or duplicate fields;
  ignore arbitrary response text/session diagnostics, and validate zero
  token/turn counters if present. No raw stdout/stderr or identity logging.
- Groups such as Claude/GPT models are **Antigravity** model entitlements,
  not Codex or Claude Code account quotas. No synthetic data if Google
  Enterprise/API-key/PAYG does not provide a quota group. Do not query
  /credits, use key-based endpoints, or read unrelated billing data.

## Evidence and gate

Official [usage subcommand](https://antigravity.google/docs/cli/commands/usage/)
supports shell JSON without an interactive session; [CLI reference](https://antigravity.google/docs/cli/reference/)
documents login --status exit 0/1 and --version; [changelog](https://antigravity.google/docs/changelog/?tab=cli&version=1.5.28)
documents standalone login/logout support. Google does not publish a versioned
usage JSON schema for exact field validation; the candidate shape comes from
the independently researched public response reports #49657, #50247 and #48279
in t3code's public tracker (see AI_USAGE_PROVIDER_RESEARCH.md in the separate
research work). Fixtures are newly constructed fictional values, not copied
personal quota data. No assertion is made that the exact currently installed
CLI has been tested. If official output or noninteractive guarantees differ,
the integration stays unavailable; no heuristic response scraping.

Check: Checks.exe --antigravity-usage executes pure parser tests and fake
runner only. It never uses the production runner.
