// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Connections;

/// <summary>A <c>finally</c> block cleans up what the method never got.</summary>
public sealed class PooledConnectionProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Connections.QueryRunner.Execute";

    private ConnectionPool _pool;
    private QueryRunner _runner;

    public override string Name => "pooled-connection";

    public override string Title => "The pool is empty, so there is no connection to query with, but the cleanup returns it all the same.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Local("connection", Method),
        ValueSource.Return("DumpMiner.CrashPrograms.Connections.ConnectionPool.Rent").AsKey());

    public override void Arrange()
    {
        _pool = new ConnectionPool(size: 1);
        _pool.Rent();
        _runner = new QueryRunner(_pool);
    }

    public override void Repair() => _pool.Add();

    public override void Run() => _runner.Execute("select 1");
}

public sealed class PooledConnection(ConnectionPool pool)
{
    public int Queries;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Release() => pool.Return(this);
}

public sealed class ConnectionPool
{
    private readonly Stack<PooledConnection> _free = [];

    public ConnectionPool(int size)
    {
        for (int i = 0; i < size; i++)
        {
            Add();
        }
    }

    public void Add() => _free.Push(new PooledConnection(this));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public PooledConnection Rent() => _free.Count > 0 ? _free.Pop() : null;

    public void Return(PooledConnection connection) => _free.Push(connection);
}

public sealed class QueryRunner(ConnectionPool pool)
{
    private int _rows;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Execute(string query)
    {
        PooledConnection connection = pool.Rent();
        try
        {
            if (connection != null)
            {
                connection.Queries++;
                _rows += query.Length;
            }
        }
        finally
        {
            connection.Release();
        }

        return _rows;
    }
}
