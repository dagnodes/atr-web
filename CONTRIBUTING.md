# Contributing

## Licence

Contributions are made under the MIT licence (`LICENSE`) unless a file states another. A file under another licence
states it in its own `SPDX-License-Identifier` header or in an annotation of `REUSE.toml`, which also supplies the
copyright of every file that does not state its own ([REUSE](https://reuse.software)).

## Sign-off

Every commit carries a `Signed-off-by: Name <email>` trailer that matches its author; `git commit -s` adds it. The
trailer certifies the [Developer Certificate of Origin 1.1](https://developercertificate.org/): that you wrote the
change, or have the right to submit it, under the licence the file states. It is a certification, not
a cryptographic signature. A `Co-Authored-By` trailer names a person who also signs off, so a commit does not carry
a co-author trailer for a tool or a model, which cannot certify the DCO.

## Commits and pull requests

A commit subject is a [Conventional Commit](https://www.conventionalcommits.org/): `type(scope): summary`. A pull
request targets `develop`.
