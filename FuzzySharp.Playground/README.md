# FuzzySharp Playground

Standalone Blazor WebAssembly application. Scores are computed by a project reference to the current library, not a JavaScript reimplementation or an HTTP service.

Run locally with the .NET 10 SDK:

```sh
dotnet run --project FuzzySharp.Playground -p:GeneratePackageOnBuild=false
```

The GitHub Pages workflow publishes the application on master and validates publishing on pull requests. In repository Settings → Pages → Build and deployment, choose **GitHub Actions** as the source. The workflow derives the project-site base path from the repository name (currently `/Raffinert.FuzzySharp/`). Local development continues to use `/`.

Inputs are capped at 256 UTF-16 code units to keep interactive calculations responsive. The permutation-based abbreviation scorers are skipped for inputs containing more than 12 letter runs or no letter tokens. The threshold can either highlight exact scores or be passed to the actual similarity APIs. Raw distance values are always exact. No benchmark timings are shown: browser WebAssembly does not represent native .NET performance.
