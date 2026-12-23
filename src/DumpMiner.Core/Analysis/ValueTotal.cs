// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner.Analysis;

/// <summary>
/// The total of a number over many objects: exact for whole numbers and for decimals, as .NET adds doubles for
/// floating-point ones.
/// </summary>
internal struct ValueTotal
{
    private Int128 _whole;
    private decimal _exact;
    private double _real;
    private bool _anyExact;
    private bool _anyReal;

    /// <summary>Number of values added.</summary>
    public long Count { get; private set; }

    public void Add(HeapValue value)
    {
        Count++;
        switch (value.Form)
        {
            case ValueForm.Integer:
                _whole += value.Integer;
                break;
            case ValueForm.Decimal when !_anyReal && TryAdd(_exact, value.Decimal, out decimal sum):
                (_exact, _anyExact) = (sum, true);
                break;
            default:
                (_real, _anyReal) = (_real + value.ToDouble(), true);
                break;
        }
    }

    /// <summary>The total as a number that orders as it does.</summary>
    public readonly ulong ToOrder() => HeapValue.Order(ToDouble());

    public readonly double ToDouble() => (double)_whole + (double)_exact + _real;

    public readonly HeapQueryValue ToValue() => this switch
    {
        { _anyReal: true } => new HeapQueryValue { Kind = QueryValueKind.Number, Text = ToDouble().ToString("R", CultureInfo.InvariantCulture) },
        { _anyExact: true } => new HeapQueryValue { Kind = QueryValueKind.Number, Text = ValueKeys.Normal(_exact + (decimal)_whole).ToString(CultureInfo.InvariantCulture) },
        _ => new HeapQueryValue { Kind = QueryValueKind.Integer, Text = _whole.ToString(CultureInfo.InvariantCulture) },
    };

    // Past the largest decimal the total goes on as a double.
    private static bool TryAdd(decimal total, decimal value, out decimal sum)
    {
        try
        {
            sum = total + value;
            return true;
        }
        catch (OverflowException)
        {
            sum = 0;
            return false;
        }
    }
}
