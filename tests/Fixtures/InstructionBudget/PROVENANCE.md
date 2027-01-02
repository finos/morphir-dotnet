# Instruction budget guest

`over-default` is a backend for the target `text`, written for the tests of `morphir generate --instructions`
([#724](https://github.com/finos/morphir-dotnet/issues/724)). Its `generateModel` call runs 5.5 billion instructions,
which is more than the default budget of 5,000,000,000, and then answers with the file `busy.txt`. It speaks MEP
`0.2.0-draft.1` and answers the calls of one session in their fixed order.

The `.wasm` was assembled from the adjacent `.wat` with `wasm-tools parse` of wasm-tools 1.259.0. The fixture catalog
pins both files. The black-box scenarios of `Integration/GenerationInstructionBudget.feature` copy the binary into
their own workspaces.

| File | SHA-256 |
| --- | --- |
| `over-default.wat` | `110991b950c2f4b19ccabd3a4cec882ef50181d7ae810fe92ebd7cc7485860ed` |
| `over-default.wasm` | `3952881c56d3f0303a3b15d4e9db37231a09c0c36c1a4e2e9cfd034dc61d8f5b` |
