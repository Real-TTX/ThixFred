// LinuxShortcut 1 – a copy from MatLauncher tools/linux/LinuxShortcut.cs (docs/LINUX.md); the same in every app, only the namespace differs
using Tmds.DBus.Protocol;

namespace ThixFred.Core.Platform;

/// <summary>What became of the shortcut: null for <paramref name="Keys"/>, the person said no; else the keys in the words of the desktop ("Press &lt;Control&gt;space", "Ctrl+Space").</summary>
internal sealed record LinuxShortcutAnswer(string? Keys);

/// <summary>
/// The global shortcut in a Wayland session. No program can take one there (<c>LinuxDesk.CanGrab</c>): the desktop keeps it and tells the app when it is pressed (the portal
/// org.freedesktop.portal.GlobalShortcuts: GNOME from version 48, Plasma from 5.27). It asks the person once for every id, and they may choose other keys there.
/// </summary>
internal static class LinuxShortcut
{
    private const string Desktop = "org.freedesktop.portal.Desktop", Desk = "/org/freedesktop/portal/desktop", Portal = "org.freedesktop.portal.GlobalShortcuts";

    private static Connection? _bus;
    private static volatile bool _isSuspended;

    /// <summary>
    /// Asks the desktop for a shortcut; the one from before ends. Null: this desktop keeps none for programs. <paramref name="app"/>: the entry of the app in the menu ("ThixClip" for
    /// ThixClip.desktop), by it the desktop knows who asks. <paramref name="id"/>: a new one asks the person again. <paramref name="keys"/>: "CTRL+ALT+v". <paramref name="pressed"/> comes on
    /// a thread of its own.
    /// </summary>
    public static async Task<LinuxShortcutAnswer?> BindAsync(string app, string id, string description, string keys, Action pressed)
    {
        if (Address.Session is not { } address)
        {
            return null;
        }

        var bus = new Connection(address);
        Interlocked.Exchange(ref _bus, bus)?.Dispose();
        try
        {
            await bus.ConnectAsync().ConfigureAwait(false);
            try
            {
                await bus.CallMethodAsync(Call(bus, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}", (ref MessageWriter writer) =>
                {
                    writer.WriteString(app);
                    writer.WriteDictionary(new Dictionary<string, VariantValue>());
                })).ConfigureAwait(false);
            }
            catch (DBusException)
            {
                // an older portal finds out by itself who asks
            }

            var created = await AskAsync(bus, token => Call(bus, Portal, "CreateSession", "a{sv}", (ref MessageWriter writer) =>
                writer.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token, ["session_handle_token"] = token }))).ConfigureAwait(false);
            if (created is null || !created.TryGetValue("session_handle", out var handle))
            {
                return null;
            }

            await bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = Desktop, Interface = Portal, Member = "Activated", Path = Desk },
                static (Message message, object? _) =>
                {
                    var reader = message.GetBodyReader();
                    reader.ReadObjectPath();
                    return reader.ReadString();
                },
                (Exception? error, string activated, object? _, object? _) =>
                {
                    if (error is null && activated == id && !_isSuspended)
                    {
                        pressed();
                    }
                }, ObserverFlags.None).ConfigureAwait(false);

            var session = handle.Type == VariantValueType.ObjectPath ? handle.GetObjectPathAsString() : handle.GetString();
            var bound = await AskAsync(bus, token => Call(bus, Portal, "BindShortcuts", "oa(sa{sv})sa{sv}", (ref MessageWriter writer) =>
            {
                writer.WriteObjectPath(session);
                var shortcuts = writer.WriteArrayStart(DBusType.Struct);
                writer.WriteStructureStart();
                writer.WriteString(id);
                writer.WriteDictionary(new Dictionary<string, VariantValue> { ["description"] = description, ["preferred_trigger"] = keys });
                writer.WriteArrayEnd(shortcuts);
                writer.WriteString(""); // no window: at the start there is none
                writer.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token });
            })).ConfigureAwait(false);
            return new LinuxShortcutAnswer(bound is null ? null : KeysOf(bound, id));
        }
        catch (Exception exception) when (exception is DBusException or ConnectException or DisconnectedException or ObjectDisposedException)
        {
            return null; // no portal, or one without shortcuts; or the app asked for another one meanwhile
        }
    }

    public static void Unbind() => Interlocked.Exchange(ref _bus, null)?.Dispose();

    /// <summary>While a new shortcut is recorded the present one does nothing.</summary>
    public static void Suspend(bool isSuspended) => _isSuspended = isSuspended;

    /// <summary>The keys the desktop has for the shortcut now; null when the person took them away.</summary>
    private static string? KeysOf(Dictionary<string, VariantValue> answer, string id)
    {
        if (answer.TryGetValue("shortcuts", out var shortcuts))
        {
            for (var index = 0; index < shortcuts.Count; index++)
            {
                var shortcut = shortcuts.GetItem(index);
                if (shortcut.GetItem(0).GetString() == id && shortcut.GetItem(1).GetDictionary<string, VariantValue>().TryGetValue("trigger_description", out var keys))
                {
                    return keys.GetString() is { Length: > 0 } words ? words : null;
                }
            }
        }

        return null;
    }

    private delegate void Body(ref MessageWriter writer);

    private static MessageBuffer Call(Connection bus, string portal, string method, string signature, Body write)
    {
        var writer = bus.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(destination: Desktop, path: Desk, @interface: portal, member: method, signature: signature);
            write(ref writer);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>Calls a method of the portal; its answer comes as a signal of a request object. Null: the person said no.</summary>
    private static async Task<Dictionary<string, VariantValue>?> AskAsync(Connection bus, Func<string, MessageBuffer> call)
    {
        var token = "a" + Guid.NewGuid().ToString("N");
        var request = $"/org/freedesktop/portal/desktop/request/{bus.UniqueName![1..].Replace('.', '_')}/{token}";
        var answered = new TaskCompletionSource<Dictionary<string, VariantValue>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = Desktop, Interface = "org.freedesktop.portal.Request", Member = "Response", Path = request },
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                return (Code: reader.ReadUInt32(), Values: reader.ReadDictionaryOfStringToVariantValue());
            },
            (Exception? error, (uint Code, Dictionary<string, VariantValue> Values) answer, object? _, object? _) =>
            {
                if (error is null)
                {
                    answered.TrySetResult(answer.Code == 0 ? answer.Values : null);
                }
                else
                {
                    answered.TrySetException(error);
                }
            }, ObserverFlags.EmitOnConnectionDispose).ConfigureAwait(false);
        await bus.CallMethodAsync(call(token)).ConfigureAwait(false);
        return await answered.Task.ConfigureAwait(false);
    }
}
