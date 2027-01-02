// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Morphir.Extensions.Wasm;

namespace Morphir.Tooling.Features.Extensions;

/// <summary>
/// The instructions that each call of a WASM extension may use, in Wasmtime fuel units, as <c>--instructions</c>
/// sets them. The range is the range that the pinned contract gives the option of <c>extension worker</c>.
/// </summary>
public sealed record InstructionBudget
{
    /// <summary>The option that sets the budget, for <c>compile</c>, <c>generate</c> and <c>extension worker</c>.</summary>
    public const string OptionName = "--instructions";

    private InstructionBudget(ulong units) => Units = units;

    /// <summary>The budget in Wasmtime fuel units.</summary>
    public ulong Units { get; }

    /// <summary>What a value must be, for a usage error: the option and its range.</summary>
    public static string Rule
    {
        get
        {
            var range = WasmProfileContract.Pinned.WorkerInstructionRange;
            return string.Create(CultureInfo.InvariantCulture, $"{OptionName} must be an integer from {range.Minimum} to {range.Maximum}");
        }
    }

    /// <summary>Reads decimal digits in the range of the contract. A sign, a separator and white space are refused.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out InstructionBudget? budget)
    {
        var range = WasmProfileContract.Pinned.WorkerInstructionRange;
        budget = ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var units)
            && units >= range.Minimum && units <= range.Maximum
                ? new InstructionBudget(units)
                : null;
        return budget is not null;
    }

    /// <summary>
    /// The default limits of a session with <paramref name="budget"/>, or with the default budget when it is null. A
    /// message about a budget that a call used names the option.
    /// </summary>
    internal static SessionLimits SessionLimitsOf(InstructionBudget? budget)
    {
        var defaults = SessionLimits.Default;
        return defaults with
        {
            InstructionBudget = budget?.Units ?? defaults.InstructionBudget,
            InstructionBudgetSetting = OptionName,
        };
    }

    /// <inheritdoc />
    public override string ToString() => Units.ToString(CultureInfo.InvariantCulture);
}
