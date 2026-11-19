# Changelog

All notable changes to this package are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.1.0] - Unreleased

The first version (phase U0, PLAI-240). Implements client contract 0.1.

### Added

- `Plaiful.Core`: `PlaifulResult<T>` and `PlaifulError`, `ContractVersion`, the per-environment config model and a
  parser for every published form of a product's client configuration, the retry policy, `ApiClient` (one token
  refresh on `401`), `ContentReader` (`/game/{agent}` paging), the asset URL rule, and an ETag disk cache.
- `Plaiful.Unity`: `UnityHttp`, `MainThreadDispatcher` (edit mode and play mode), the `PlaifulConfig` asset.
- `Plaiful.Content`: `Plaiful.Content` (records) and `Plaiful.Assets` (textures through the disk cache).
- `Plaiful`: the `Plaiful` entry point.
- **Window › Plaiful**: sign-in by device approval, the product list, writing the config for every environment,
  the build environment with a prod guard, and Validate setup.
- The Quickstart sample, part 1: list records and show an image.
