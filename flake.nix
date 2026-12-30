{
  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-26.11";

  outputs =
    { nixpkgs, ... }:
    {
      devShells =
        nixpkgs.lib.genAttrs
          [
            "x86_64-linux"
            "aarch64-linux"
            "aarch64-darwin"
          ]
          (
            system:
            let
              pkgs = nixpkgs.legacyPackages.${system};
            in
            {
              # For scripts/pack. The .NET that Nix builds itself only runs on a Linux as new as this one.
              release = pkgs.mkShellNoCC {
                packages = [
                  pkgs.dotnetCorePackages.sdk_10_0-bin
                  pkgs.jq
                  pkgs.rcodesign
                  pkgs.zip
                ];
                # Its packages have no licence inside. This is the same build of the same version, with those of all libraries in it.
                PDFIUM = pkgs.fetchzip {
                  url = "https://github.com/bblanchon/pdfium-binaries/releases/download/chromium/8244/pdfium-linux-x64.tgz";
                  hash = "sha256-EwK5kcSbEs5Obk985PQCY7LGv57F9X6RtCyTT+7zUl4=";
                  stripRoot = false;
                };
                DOTNET_CLI_TELEMETRY_OPTOUT = 1;
                DOTNET_NOLOGO = 1;
              };
              default = pkgs.mkShellNoCC {
                packages = [
                  pkgs.actionlint
                  pkgs.dotnet-sdk_10
                  pkgs.exiftool
                  pkgs.git
                  pkgs.jq
                  pkgs.nixfmt
                  pkgs.shellcheck
                  pkgs.shfmt
                ];
                DOTNET_CLI_TELEMETRY_OPTOUT = 1;
                DOTNET_NOLOGO = 1;
                shellHook = "git config core.hooksPath .githooks";
              };
            }
          );
    };
}
