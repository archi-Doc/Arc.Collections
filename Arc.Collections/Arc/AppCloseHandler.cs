// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Arc;

/// <summary>
/// Runs a handler once when the process exits or, on Windows, when the console window is closed.
/// </summary>
/// <remarks>
/// <b>Use when:</b> An application must save state or release external resources before it closes.<br/>
/// <b>Events:</b> <c>AppDomain.ProcessExit</c> and, on Windows, CTRL_CLOSE_EVENT. Ctrl+C and other console control events are not handled; use
/// <see cref="System.Console.CancelKeyPress"/> for Ctrl+C.<br/>
/// <b>Single handler:</b> Only the first registered handler is used, for the lifetime of the process. It cannot be removed, and it may run on any
/// thread.
/// </remarks>
/// <example>
/// <code>
/// AppCloseHandler.Register(() =&gt; Console.WriteLine("Closing"));
/// </code>
/// </example>
public static partial class AppCloseHandler
{
    private const int CtrlCloseEvent = 2; // CTRL_CLOSE_EVENT

    private static readonly object SyncObject = new();
    private static readonly ConsoleEventDelegate ConsoleEventHandler = ConsoleEventCallback;

    private static Action? registeredHandler;
    private static int handlerInvoked;

    /// <summary>
    /// Registers the handler. Call this once during startup: only the first registered handler is used, and later calls are ignored without an error.
    /// </summary>
    /// <param name="handler">The action to run. It runs at most once and should finish quickly, because the process is about to end.</param>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public static void Register(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (SyncObject)
        {
            if (registeredHandler is not null)
            {
                return;
            }

            registeredHandler = handler;
            AppDomain.CurrentDomain.ProcessExit += ProcessExitCallback;

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    _ = SetConsoleCtrlHandler(ConsoleEventHandler, true);
                }
                catch (DllNotFoundException)
                {
                }
                catch (EntryPointNotFoundException)
                {
                }
            }
        }
    }

    private static void ProcessExitCallback(object? sender, EventArgs e)
        => InvokeHandler();

    private static void InvokeHandler()
    {
        if (Interlocked.Exchange(ref handlerInvoked, 1) == 0)
        {
            Volatile.Read(ref registeredHandler)?.Invoke();
        }
    }

    private static bool ConsoleEventCallback(int eventType)
    {
        if (eventType == CtrlCloseEvent)
        {
            InvokeHandler();
            return true;
        }

        return false;
    }

    private delegate bool ConsoleEventDelegate(int eventType);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(ConsoleEventDelegate callback, [MarshalAs(UnmanagedType.Bool)] bool add);
}
