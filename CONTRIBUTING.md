# Contributing

Thank you for your interest in the project.

## Getting started

1. Clone the repository:
   ```powershell
   git clone https://github.com/leviasan/security-headers
   ```
2. Install the .NET 10 SDK.
3. Build and run the tests:
   ```powershell
   dotnet build
   dotnet test
   ```

## Workflow

- The `master` branch is protected: changes go in through pull requests only.
- Create a branch from `dev` (or `master`), make your change and open a pull request.
- CI (build and tests) must pass before merging.
- Keep pull requests focused: one logical change per PR, and one package per PR when possible.

## Guidelines

- Follow the standard a package implements (for example, the [W3C Reporting API](https://www.w3.org/TR/2025/WD-reporting-1-20250611) for `Leviasan.SecurityHeaders.Reporting`). Behavior changes must be backed by the specification.
- Add or update tests in the test project of the package (`<Package>.Tests`) for every fix and feature, and keep the coverage of the package at 100%. A new example in a README needs a test that runs it.
- Document new public members with XML comments. The build must stay free of warnings.
- Prefer the mechanisms of the framework (for example, the ASP.NET Core CORS middleware) to custom code.
- Do not make breaking changes to the public API of a released package without discussing them in an issue first (packages follow [Semantic Versioning](https://semver.org/)).
- Add a line to `CHANGELOG.md` under the upcoming version of the changed package.

## Adding a package

1. Create `Leviasan.SecurityHeaders.<Name>` and `Leviasan.SecurityHeaders.<Name>.Tests` in the repository root, and add both to `security-headers.slnx`. The folder and the project file must have the same name: the release workflow finds the project by the tag.
2. Set the package metadata and `<Version>` in the project file (the existing packages are a template) and add a `README.md` that is packed with the package.
3. Add the package to the table in the root `README.md` and a section to `CHANGELOG.md`.

## Releasing a package

Each package is released on its own with a tag `<Name>-v<Version>`, for example `Reporting-v1.0.0`. Maintainers only:

1. Set `<Version>` in the project file, update `CHANGELOG.md` and merge to `master`.
2. Tag the merge commit and push the tag:
   ```powershell
   git tag Reporting-v1.0.0
   git push origin Reporting-v1.0.0
   ```
3. The `Release` workflow checks that the tag is on `master` and matches the project version, runs the tests, publishes the package to nuget.org (Trusted Publishing) and creates a GitHub release.

## Reporting issues

For bugs, include the package and its version, the configuration, the expected result and the actual result.
Security problems must be reported privately, see [SECURITY.md](SECURITY.md).

## License

By contributing, you agree that your contributions are licensed under the project license (see [LICENSE](LICENSE)).