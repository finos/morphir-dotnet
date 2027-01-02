# Instruction budget guests

`over-default` is a backend for the target `text`, written for the tests of `morphir generate --instructions`
([#724](https://github.com/finos/morphir-dotnet/issues/724)). Its `generateModel` call runs 5.5 billion instructions,
which is more than the default budget of 5,000,000,000, and then answers with the file `busy.txt`. It speaks MEP
`0.2.0-draft.1` and answers the calls of one session in their fixed order.

`busy-frontend` is a frontend for the language `busy`, written for the tests of `morphir compile --instructions`
([#729](https://github.com/finos/morphir-dotnet/issues/729)). Its `compileModel` call runs 5 million instructions,
which is less than the default budget and more than a budget of 1,000,000, and then answers with an empty IR v4 library
of the package `acme/demo`. It speaks the same protocol version, in the same fixed order.

Each `.wasm` was assembled from the adjacent `.wat` with `wasm-tools parse` of wasm-tools 1.259.0. The fixture catalog
pins each file. The black-box scenarios of `Integration/GenerationInstructionBudget.feature` and
`Integration/CompilationInstructionBudget.feature` copy the binaries into their own workspaces.

| File | SHA-256 |
| --- | --- |
| `busy-frontend.wat` | `141e1cb9107d2338e82311f47f5816ba552555c7a3d696d6cdd32f970465a2a1` |
| `busy-frontend.wasm` | `a4465b0a4fb1a9560799166b072bbc86cd21314c94c8dc84665c82b71bd8d063` |
| `over-default.wat` | `110991b950c2f4b19ccabd3a4cec882ef50181d7ae810fe92ebd7cc7485860ed` |
| `over-default.wasm` | `3952881c56d3f0303a3b15d4e9db37231a09c0c36c1a4e2e9cfd034dc61d8f5b` |
