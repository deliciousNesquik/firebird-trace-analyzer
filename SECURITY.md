# Security Policy

## Supported versions

Only the latest release receives security fixes.

| Version        | Supported               |
| -------------- | ----------------------- |
| latest release | ✅                      |
| older releases | ❌ — please upgrade     |

## Reporting a vulnerability

Please **do not** open a public GitHub issue for anything you believe is exploitable.

Report it privately via GitHub's **Private Vulnerability Reporting**: open the repository's
**Security** tab → **Report a vulnerability**. If that is unavailable for you, contact the
maintainer ([@deliciousNesquik](https://github.com/deliciousNesquik)) directly.

Include what you can of the following:

- a description of the issue and its impact;
- the affected version (release tag or commit);
- steps to reproduce, or a (sanitized) trace file that triggers it;
- any mitigation you are aware of.

## What qualifies

- exposure or insecure storage of SSH credentials (passwords, key passphrases);
- bypassing SSH host-key verification, man-in-the-middle on remote log downloads;
- path traversal or arbitrary file overwrite via downloaded filenames or report-template ids;
- escaping the read-only event-store SQL console into a write;
- code execution or unbounded resource consumption (OOM, hang) caused by a crafted trace file;
- injection into generated reports (PDF, DOCX, XLSX, CSV).

## What does not qualify

- an attacker who already has local code execution on the user's machine;
- missing hardening with no concrete attack path;
- vulnerabilities in third-party dependencies — please report them upstream and notify us;
- social engineering or physical-access scenarios.

## Built-in mitigations

Context for assessing reports — what the app already does:

- SSH host keys are verified trust-on-first-use against `known_hosts`;
- passwords and key passphrases live in the OS credential store (with an AES-256-GCM encrypted
  fallback) and are never written to profile files; the keychain password is passed via stdin,
  not the command line;
- downloaded filenames and report-template ids are path-traversal protected;
- the event-store SQL console is read-only by design;
- parser failures never throw — they become warnings; a block-size cap bounds memory on
  malformed logs.

## Commitments

- acknowledgment within 3 business days;
- fixes ship as soon as practical; critical issues get an out-of-band patch release;
- reporters are credited in the release notes unless they prefer to stay anonymous;
- please coordinate disclosure: give the fix time to ship before publishing details.
