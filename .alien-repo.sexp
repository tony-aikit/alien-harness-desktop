;; .alien-repo.sexp -- Declarative Alien sibling repository gate configuration.
;; Pure-Alien (.aln) is mandatory for all desktop kernel, IR, and leaf plugins.
;; Non-.aln paths listed below are strictly native macOS SwiftUI & Windows WPF shells,
;; declarative JSON specs/configs, cross-platform verification glue, and GitHub CI templates.
(alien-repo
  (allow-non-aln
    "Makefile"
    "LICENSE"
    "README.md"
    "AGENTS.md"
    "ALIEN_REV"
    "ade-budgets.json"
    ".gitignore"
    ".github/"
    "agul/"
    "config/"
    "docs/"
    "macos/"
    "windows/"
    "scripts/"
    "vitals/"))
