@integration @needs-generation
Feature: Set the instruction budget of a WASM backend
  generate stops a call of a WASM backend that uses more instructions than its budget. --instructions sets
  another budget for the calls of one run, and the message of a call that used its budget names the option.

  @needs-wasm-guests
  Scenario: A call over the default budget fails, and the message names the option
    Given a valid IR v4 model
    And a project whose WASM backend for "text" needs more instructions than the default budget
    When I generate "text" from the model for the project
    Then generation exits with 2 and one JSON report
    And the generation report has the diagnostic "extension.protocol_error" that names "extension.budget_exhausted"
    And the generation report has the diagnostic "extension.protocol_error" that names "set a higher budget with --instructions"
    And the output directory is not there

  @needs-wasm-guests
  Scenario: The same call passes with a higher budget
    Given a valid IR v4 model
    And a project whose WASM backend for "text" needs more instructions than the default budget
    When I generate "text" from the model for the project with an instruction budget of "8000000000"
    Then generation exits with 0 and one JSON report
    And the generation report lists only the artifact "busy.txt"
    And each artifact of the generation report is a file of the output

  Scenario Outline: A budget that is not an integer of the range is a usage error
    Given a valid IR v4 model
    When I generate "fsharp" from the model with an instruction budget of "<budget>"
    Then generation exits with 2 and one JSON report
    And the generation report says that the generation failed with the kind "invocation"
    And the generation report has the diagnostic "generate.invalid_instructions" that names "--instructions must be an integer from 1 to 9007199254740991"
    And the output directory is not there

    Examples:
      | budget           |
      | many             |
      | 0                |
      | 1.5              |
      | 9007199254740992 |

  Scenario: A budget for a backend that is not a WASM module is a usage error
    Given a valid IR v4 model
    When I generate "fsharp" from the model with an instruction budget of "8000000000"
    Then generation exits with 2 and one JSON report
    And the generation report says that the generation failed with the kind "invocation"
    And the generation report has the diagnostic "generate.invalid_instructions" that names "WASM backend"
    And the output directory is not there
