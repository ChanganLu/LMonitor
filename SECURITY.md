# Security policy

LMonitor can connect to remote machines over SSH and deploy a small Agent into
the user's home directory. Treat its configuration and binaries as sensitive.

## Reporting

Please do not open a public issue for a suspected vulnerability. Open a private
GitHub security advisory for this repository, or contact the maintainer through
the repository profile.

## Scope

In scope: credential handling, SSH host-key verification, Agent deployment
authentication, TLS configuration, command injection, path traversal, unsafe
deserialization, and update/release integrity.

Out of scope: issues caused by granting LMonitor credentials to machines the
user does not control, or by accepting an SSH host key without verification.

## Release integrity

Release assets include `SHA256SUMS.txt`. Verify it before running a downloaded
executable. Windows releases should be Authenticode-signed once a certificate
is available; macOS builds, when added, must be Developer ID signed and
notarized.
