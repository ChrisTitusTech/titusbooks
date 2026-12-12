# Security

[Report a vulnerability privately](https://github.com/ChrisTitusTech/titusbooks/security/advisories/new). Keep security findings out of public issues and pull requests until a fix is available.

Include the affected desktop and API versions, operating system, expected behavior, impact, and steps to reproduce with invented data. Remove real transactions, account numbers, customer details, credentials, connection strings, and private hostnames from logs and screenshots.

## Deployment boundary

The API has no built-in authentication. Anyone who can reach it can read or change bookkeeping records. Restrict it to trusted clients and keep PostgreSQL accessible only to the API host. Use HTTPS for remote connections. The desktop needs only the API address.

For a local test with disposable data, see the [private Linux trial](README.md#private-csv-trial-on-linux).
