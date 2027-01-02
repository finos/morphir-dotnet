@integration @needs-compilation
Feature: Set the instruction budget of a WASM frontend
  compile stops a call of a WASM frontend that uses more instructions than its budget. --instructions sets
  another budget for the calls of one run, and the message of a call that used its budget names the option.

  @needs-wasm-guests
  Scenario: A WASM frontend compiles with the default budget
    Given a project whose WASM frontend for "busy" runs 5 million instructions
    When I compile the source file with the WASM frontend for "busy"
    Then compilation exits with 0 and one JSON report
    And the published IR declares format version 4

  @needs-wasm-guests
  Scenario: A call over the budget fails, and the message names the option
    Given a project whose WASM frontend for "busy" runs 5 million instructions
    When I compile the "busy" source file with an instruction budget of "1000000"
    Then compilation exits with 2 and one JSON report
    And the compilation report has the diagnostic "extension.protocol_error" that names "extension.budget_exhausted"
    And the compilation report has the diagnostic "extension.protocol_error" that names "set a higher budget with --instructions"
    And no IR is published

  Scenario Outline: A budget that is not an integer of the range is a usage error
    Given the C# source file "src/Pricing.cs" of the package "acme/demo"
    When I compile the "csharp" source file with an instruction budget of "<budget>"
    Then compilation exits with 2 and one JSON report
    And the compilation report has the diagnostic "compile.invalid_arguments" that names "--instructions must be an integer from 1 to 9007199254740991"
    And no IR is published

    Examples:
      | budget           |
      | 0                |
      | 1.5              |
      | 9007199254740992 |

  Scenario: A budget for a frontend that is not a WASM module is a usage error
    Given the C# source file "src/Pricing.cs" of the package "acme/demo"
    When I compile the "csharp" source file with an instruction budget of "8000000000"
    Then compilation exits with 2 and one JSON report
    And the compilation report has the diagnostic "compile.invalid_arguments" that names "WASM frontend"
    And no IR is published
