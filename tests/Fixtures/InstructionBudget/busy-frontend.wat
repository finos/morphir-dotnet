;; A frontend whose compile needs a known number of instructions, for the tests of morphir compile --instructions.
;; A session makes three calls in a fixed order: initialize, compileModel and shutdown. The host gives the guest no
;; notification, because the guest does not ask for them. The guest counts the calls and does not read its input.
;; In compileModel it runs a loop of 1,000,000 steps of five instructions each: 5 million, far less than the default
;; budget and more than a budget of 1,000,000. Then it answers with an empty IR v4 library of the package acme/demo.
(module
  (import "extism:host/env" "alloc" (func $alloc (param i64) (result i64)))
  (import "extism:host/env" "store_u8" (func $store (param i64 i32)))
  (import "extism:host/env" "output_set" (func $out (param i64 i64)))
  (memory 1)
  (data (i32.const 0) "{\"jsonrpc\":\"2.0\",\"id\":0,\"result\":{\"protocolVersion\":\"0.2.0-draft.1\",\"extension\":{\"id\":\"org.example.busy\",\"name\":\"Busy\",\"version\":\"1.0.0\",\"types\":[\"frontend\"]},\"capabilities\":{\"frontend\":{\"languages\":[{\"id\":\"busy\",\"fileExtensions\":[\".busy\"]}],\"irVersions\":[\"4.0.0\"],\"compile\":false,\"incremental\":false,\"fragments\":false,\"multiDocument\":false},\"modelTransport\":{\"tuples\":[{\"operation\":\"morphir.frontend.compileModel\",\"profile\":\"morphir-ir\",\"codec\":\"morphir-json\",\"envelopeVersion\":\"0.1.0-draft.1\",\"irVersion\":\"4.0.0\"}],\"limits\":{\"maxEncodedBytes\":1048576,\"maxDecodedBytes\":786432,\"maxDepth\":128,\"maxNodes\":100000},\"guarantees\":[]}}}}")
  (data (i32.const 2048) "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"success\":true,\"model\":{\"envelopeVersion\":\"0.1.0-draft.1\",\"modelId\":\"acme/demo\",\"revision\":\"busy-1\",\"irVersion\":\"4.0.0\",\"profile\":\"morphir-ir\",\"payload\":{\"codec\":\"morphir-json\",\"layout\":\"single-document\",\"decodedByteLength\":113,\"sha256\":\"518eff6d024a4070b81f768e74c61faf7b90f0392e4b0635d03df1e829df632b\",\"content\":\"eyJmb3JtYXRWZXJzaW9uIjo0LCJkaXN0cmlidXRpb24iOnsiTGlicmFyeSI6eyJwYWNrYWdlTmFtZSI6ImFjbWUvZGVtbyIsImRlcGVuZGVuY2llcyI6e30sImRlZiI6eyJtb2R1bGVzIjp7fX19fX0=\"},\"evidence\":[],\"critical\":[]},\"diagnostics\":[],\"modules\":[]}}")
  (data (i32.const 4096) "{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":null}")
  (global $call (mut i32) (i32.const 0))

  (func $reply (param $from i32) (param $length i32) (local $offset i64) (local $index i32)
    (local.set $offset (call $alloc (i64.extend_i32_u (local.get $length))))
    (loop $copy
      (call $store (i64.add (local.get $offset) (i64.extend_i32_u (local.get $index)))
        (i32.load8_u (i32.add (local.get $from) (local.get $index))))
      (local.set $index (i32.add (local.get $index) (i32.const 1)))
      (br_if $copy (i32.lt_u (local.get $index) (local.get $length))))
    (call $out (local.get $offset) (i64.extend_i32_u (local.get $length))))

  (func $work (local $left i32)
    (local.set $left (i32.const 1000000))
    (loop $step
      (br_if $step (local.tee $left (i32.sub (local.get $left) (i32.const 1))))))

  (func (export "handle") (result i32) (local $this i32)
    (local.set $this (global.get $call))
    (global.set $call (i32.add (local.get $this) (i32.const 1)))
    (if (i32.eqz (local.get $this))
      (then (call $reply (i32.const 0) (i32.const 631))))
    (if (i32.eq (local.get $this) (i32.const 1))
      (then
        (call $work)
        (call $reply (i32.const 2048) (i32.const 564))))
    (if (i32.eq (local.get $this) (i32.const 2))
      (then (call $reply (i32.const 4096) (i32.const 38))))
    (i32.const 0)))
