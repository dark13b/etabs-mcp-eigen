## Summary

<!-- Describe what this PR changes and link related issues. -->

## Safety & IP Hygiene Checklist

- [ ] No proprietary CSI binaries (`ETABSv1.dll`, `CSiAPIv1.dll`) or CSI manuals added
- [ ] No real project `.EDB` / `.$et` / `.e2k` / solver files, client names, or personal paths added
- [ ] Safe defaults preserved (`InspectOnly` default, explicit confirmation + human approval gate for edits, zero outbound network calls, sanitized `audit.jsonl`)
- [ ] ETABS-free tests pass (`dotnet test tests/EtabsMcp.Tests/EtabsMcp.Tests.csproj -c Release --filter "Category!=RequiresEtabs"`)
- [ ] Live ETABS verification run (if applicable): `N/A` / `ETABS 22.7.0`
