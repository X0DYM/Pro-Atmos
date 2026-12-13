# Contributing to Pro-Atmos

[Русский](../CONTRIBUTING.md)

You can help with EQ fixes, device support, translations or documentation. For a bug report, include the Pro-Atmos version, operating system, steps to reproduce and what happened. For audio issues, include how the device connects and when you can hear the problem. In 0.11.0, open **Output diagnostics → Support**, review the short report and copy it. Remove device names and IDs, home directory paths and usernames from any additional material before posting. [Report a bug or suggest a feature](https://github.com/X0DYM/Pro-Atmos/issues/new)

## Propose a change

1. Fork the repository on GitHub, clone your fork and create a working branch from the latest `master`.
2. Build with the .NET version in `global.json`. Start with the shared DSP test below. For installer, interface or audio-path changes, also test the affected workflow on the target operating system. [Build and verification instructions](../README.en.md#build-and-verify)
3. Push your branch to your fork and open a pull request against `master` in the upstream repository. Explain what changes for the user and how you tested it. For interface changes, attach a screenshot. For audio changes, include the sample rate, channel layout and test method. [Open a pull request](https://github.com/X0DYM/Pro-Atmos/compare) · [GitHub Actions checks](https://github.com/X0DYM/Pro-Atmos/actions)

```bash
dotnet run --project tests/EffectsChecks/EffectsChecks.csproj -c Release
```

## Develop your own fork

You can publish your own versions. When distributing a modified build, identify the changes and provide recipients with the corresponding source under the GPL. You can release a fork without submitting changes upstream. When contributing here, follow the licence of the files you change and preserve the credits for third-party code and data. [Pro-Atmos licence](../LICENSE) · [Third-party terms](../README.en.md#licence)
