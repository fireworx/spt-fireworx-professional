using System;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace Professional;

/// <summary>Helpers for the IL2CPP game (SPT 5.0): calls that take .NET types or arrays in the old game take the Il2Cpp ones here.</summary>
internal static class Il2
{
    /// <summary>new GameObject(name, types): the component types as Il2Cpp types.</summary>
    internal static GameObject Go(string name, params Type[] types)
    {
        var array = new Il2CppReferenceArray<Il2CppSystem.Type>(types.Length);
        for (var i = 0; i < types.Length; i++)
        {
            array[i] = Il2CppType.From(types[i]);
        }

        return new GameObject(name, array);
    }

    internal static Il2CppSystem.Type Of(Type type) => Il2CppType.From(type);

    /// <summary>
    /// The loot item is a body (a dead player or bot, or a body kept from an earlier raid). The game's list of loot hands out its things as LootItem; the plain type test "is Corpse" is not to be
    /// trusted on such an interop object, the cast asks the game (author 2026-12-08). A loose equipment root counts as a body as well.
    /// </summary>
    internal static bool IsBody(EFT.Interactive.LootItem item) => item != null && (item.TryCast<EFT.Interactive.Corpse>() != null || item.Item?.TryCast<EFT.InventoryLogic.InventoryEquipment>() != null);

    /// <summary>SPT 5.0 reports a running raid as GameStatus.Running (4.x used Started); both mean the raid is live.</summary>
    internal static bool RaidRunning(EFT.GameStatus status) => status is EFT.GameStatus.Running or EFT.GameStatus.Started;

    /// <summary>The body behind the loot item, or null.</summary>
    internal static EFT.Interactive.Corpse Body(EFT.Interactive.LootItem item) => item?.TryCast<EFT.Interactive.Corpse>();

    private static bool _poolTold;

    /// <summary>Loads the models of resources into the raid pools. SPT 5.0 port: the call of the game changed (it needs the Pools object of the raid and Il2Cpp lists), not ported yet.</summary>
    internal static System.Threading.Tasks.Task LoadPool(EFT.ResourceKey[] resources)
    {
        // the models of items that were not in the raid at its start (a purchase, a message, a reward): loaded into the raid pools like the game does for the loot, or using the item breaks hands and camera
        var factory = Comfort.Common.Singleton<EFT.ObjectsFactory>.Instance;
        if (factory == null || resources == null || resources.Length == 0)
        {
            return System.Threading.Tasks.Task.CompletedTask;
        }

        var list = new Il2CppSystem.Collections.Generic.List<EFT.ResourceKey>();
        foreach (var resource in resources)
        {
            if (resource != null)
            {
                list.Add(resource);
            }
        }

        if (!_poolTold)
        {
            _poolTold = true;
            Plugin.Log("TEST raid pools: " + list.Count + " model(s) of new items are loaded - ok.");
        }

        var task = factory.LoadBundlesAndCreatePools(EFT.ObjectsFactory.PoolsCategory.Raid, EFT.ObjectsFactory.AssemblyType.Local,
            list.Cast<Il2CppSystem.Collections.Generic.ICollection<EFT.ResourceKey>>(), Diz.Jobs.JobYieldPriority.General);
        return AwaitTask(task);
    }

    /// <summary>An enum value as an Il2Cpp object (for the calls of the game that take object).</summary>
    /// <summary>A bool as an object of the game (for its dictionaries of values).</summary>
    internal static unsafe Il2CppSystem.Object BoxBool(bool value)
    {
        var raw = value;
        return new Il2CppSystem.Object(Il2CppInterop.Runtime.IL2CPP.il2cpp_value_box(Il2CppInterop.Runtime.Il2CppClassPointerStore<bool>.NativeClassPtr, (IntPtr)(&raw)));
    }

    internal static Il2CppSystem.Object Box<T>(T value) where T : struct, Enum => Il2CppSystem.Enum.ToObject(Il2CppType.Of<T>(), Convert.ToInt32(value));

    /// <summary>A task of the game (Il2Cpp) as a .NET task: it is finished when the game's task calls its continuation (no polling).</summary>
    /// <summary>A task of the game without a result as a .NET task (it ends when the game's task calls its continuation; a failure is logged, not thrown).</summary>
    internal static System.Threading.Tasks.Task AwaitTask(Il2CppSystem.Threading.Tasks.Task task)
    {
        var source = new System.Threading.Tasks.TaskCompletionSource<bool>();
        if (task == null)
        {
            source.SetResult(true);
            return source.Task;
        }

        task.ContinueWith((Il2CppSystem.Action<Il2CppSystem.Threading.Tasks.Task>)(t =>
        {
            var failed = t.IsFaulted ? t.Exception?.Message ?? "failed" : null;
            // the rest of the caller runs on the main thread (it touches the inventory and the scene)
            OnMain(() =>
            {
                if (failed != null)
                {
                    Plugin.LogError("A task of the game failed: " + failed);
                }

                source.TrySetResult(true);
            });
        }));
        return source.Task;
    }

    internal static System.Threading.Tasks.Task<T> Await<T>(Il2CppSystem.Threading.Tasks.Task<T> task)
    {
        var source = new System.Threading.Tasks.TaskCompletionSource<T>();
        if (task == null)
        {
            source.SetResult(default);
            return source.Task;
        }

        task.ContinueWith((Il2CppSystem.Action<Il2CppSystem.Threading.Tasks.Task<T>>)(t =>
        {
            Step("Await: the task of the game finished on thread " + Environment.CurrentManagedThreadId);
            try
            {
                source.SetResult(t.Result);
            }
            catch (Exception e)
            {
                source.SetException(e);
            }
        }));
        return source.Task;
    }

    /// <summary>Handlers of game events (Il2Cpp delegates): the managed handler is turned into an Il2Cpp delegate first.</summary>
    internal static Il2CppSystem.Action<A, B> Combine<A, B>(Il2CppSystem.Action<A, B> source, Action<A, B> handler)
        => Il2CppSystem.Delegate.Combine(source, DelegateSupport.ConvertDelegate<Il2CppSystem.Action<A, B>>(handler))?.TryCast<Il2CppSystem.Action<A, B>>();

    internal static Il2CppSystem.Action<A, B> Remove<A, B>(Il2CppSystem.Action<A, B> source, Action<A, B> handler)
        => Il2CppSystem.Delegate.Remove(source, DelegateSupport.ConvertDelegate<Il2CppSystem.Action<A, B>>(handler))?.TryCast<Il2CppSystem.Action<A, B>>();

    internal static int HandlerCount(Il2CppSystem.Delegate handlers) => handlers?.GetInvocationList()?.Length ?? 0;

    /// <summary>A .NET sequence as the Il2Cpp list that the calls of the game take.</summary>
    internal static Il2CppSystem.Collections.Generic.List<T> ToList<T>(System.Collections.Generic.IEnumerable<T> items)
    {
        var list = new Il2CppSystem.Collections.Generic.List<T>();
        foreach (var item in items)
        {
            list.Add(item);
        }

        return list;
    }

    private static readonly System.Collections.Concurrent.ConcurrentQueue<Action> MainQueue = new();

    /// <summary>Something that must run on the main thread (Unity): it waits here until the next frame of the plugin.</summary>
    internal static void OnMain(Action action) => MainQueue.Enqueue(action);

    internal static void PumpMain()
    {
        while (MainQueue.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.LogError("Main thread job: " + e);
            }
        }
    }

    /// <summary>The finished result of a task of the game is given to the handler on the main thread (the game's task does not give up its result any other way); the task itself is not changed.</summary>
    internal static void Then<T>(Il2CppSystem.Threading.Tasks.Task<T> task, Action<T> done)
    {
        if (task == null)
        {
            return;
        }

        task.ContinueWith((Il2CppSystem.Action<Il2CppSystem.Threading.Tasks.Task<T>>)(t =>
        {
            Step("Then: the task of the game finished on thread " + Environment.CurrentManagedThreadId);
            T result;
            try
            {
                result = t.Result;
            }
            catch (Exception e)
            {
                OnMain(() => Plugin.LogError("Task of the game failed: " + e.Message));
                return;
            }

            OnMain(() => done(result));
        }));
    }

    /// <summary>A finished task of the game (Il2Cpp) with a value.</summary>
    internal static Il2CppSystem.Threading.Tasks.Task<T> Completed<T>(T value)
    {
        var source = new Il2CppSystem.Threading.Tasks.TaskCompletionSource<T>();
        source.SetResult(value);
        return source.Task;
    }

    /// <summary>A .NET task as a task of the game: it finishes on the main thread when the .NET task has finished.</summary>
    internal static Il2CppSystem.Threading.Tasks.Task<T> Bridge<T>(System.Threading.Tasks.Task<T> task)
    {
        var source = new Il2CppSystem.Threading.Tasks.TaskCompletionSource<T>();
        task.ContinueWith(t => OnMain(() =>
        {
            if (t.IsFaulted || t.IsCanceled)
            {
                Plugin.LogError("A task given to the game failed: " + t.Exception?.GetBaseException().Message);
                source.SetResult(default);
            }
            else
            {
                source.SetResult(t.Result);
            }
        }));
        return source.Task;
    }

    /// <summary>The same object? Wrappers of game objects are made anew now and then, so two of them for one object are compared by the pointer of the object, not by identity.</summary>
    internal static bool Same(object a, object b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        return a is Il2CppObjectBase x && b is Il2CppObjectBase y && x.Pointer != IntPtr.Zero && x.Pointer == y.Pointer;
    }

    /// <summary>SPT 5.0 port, to see where a crash of the process happened: the name of the step is written over a file at once (the last one stays).</summary>
    internal static void Step(string label)
    {
        try
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Il2).Assembly.Location) ?? ".", "step-last.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + label);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// The place of a world point on the screen in the pixels of the screen (x to the right, y upward, z the distance). With an upscaler (FSR, DLSS) the camera renders smaller than the screen and
    /// WorldToScreenPoint answers in the pixels of that smaller picture: the markers sat far off to the lower left (author 2026-12-07). The viewport is independent of that.
    /// </summary>
    private static bool _cameraTold;

    internal static Vector3 ToScreen(Camera camera, Vector3 point)
    {
        if (!_cameraTold)
        {
            _cameraTold = true;
            Plugin.Log("TEST markers: camera '" + camera.name + "' renders " + camera.pixelWidth + "x" + camera.pixelHeight + ", the screen is " + Screen.width + "x" + Screen.height + " (the markers are placed by the viewport).");
        }

        var view = camera.WorldToViewportPoint(point);
        return new Vector3(view.x * Screen.width, view.y * Screen.height, view.z);
    }

    /// <summary>The bots of a BotsList as a .NET list (the game keeps them in the set _internalStorage; the name _botOwners of the old game is gone).</summary>
    internal static System.Collections.Generic.List<EFT.BotOwner> BotOwnersOf(BotsList list)
    {
        var owners = new System.Collections.Generic.List<EFT.BotOwner>();
        var set = list?._internalStorage;
        if (set == null)
        {
            return owners;
        }

        foreach (var owner in set)
        {
            if (owner != null)
            {
                owners.Add(owner);
            }
        }

        return owners;
    }

    /// <summary>
    /// A shortcut of the settings was just pressed: the main key goes down this frame and the keys named with it are held. The IsDown of BepInEx 6 reads the keys through its own input class, which
    /// did not see the keys in the game (Ctrl+F3 never opened the debug travel); the input of Unity itself does (Ctrl+F9 works that way).
    /// </summary>
    internal static bool Down(BepInEx.Unity.IL2CPP.Configuration.KeyboardShortcut shortcut)
    {
        if (shortcut.MainKey == KeyCode.None || !Input.GetKeyDown(shortcut.MainKey))
        {
            return false;
        }

        foreach (var modifier in shortcut.Modifiers)
        {
            if (modifier != shortcut.MainKey && !Input.GetKey(modifier))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The component of an item (the game's GetItemComponent&lt;T&gt; cannot be used from here: IL2CPP has only the instances that the game itself needs, any other T crashed the process, found 2026-12-07).
    /// The components are looked through and cast one by one.
    /// </summary>
    internal static T Comp<T>(this EFT.InventoryLogic.Item item) where T : Il2CppObjectBase
    {
        var list = item?.Components;
        if (list == null)
        {
            return null;
        }

        // the wrapper that the game's object pool makes is of the type of the object itself: a plain type test, no call into the game (TryCast of a class that the game does not have crashed at the start of the menu)
        foreach (var component in list)
        {
            if (component is T found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>A .NET task without a value as a task of the game (it is finished on the main thread when the .NET task is).</summary>
    internal static Il2CppSystem.Threading.Tasks.Task BridgeTask(System.Threading.Tasks.Task task)
    {
        var source = new Il2CppSystem.Threading.Tasks.TaskCompletionSource<bool>();
        task.ContinueWith(t => OnMain(() =>
        {
            if (t.IsFaulted || t.IsCanceled)
            {
                Plugin.LogError("A task given to the game failed: " + t.Exception?.GetBaseException().Message);
            }

            source.SetResult(true);
        }));
        return source.Task;
    }
}

/// <summary>
/// A member of a game class read like a field (SPT 5.0: the fields of game classes are properties of the interop types, <c>GetField</c> finds nothing there).
/// Finds the field, or else the property of that name, with the same calls as a <see cref="System.Reflection.FieldInfo"/>.
/// </summary>
internal sealed class Acc
{
    private const System.Reflection.BindingFlags All = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
    private readonly System.Reflection.FieldInfo _field;
    private readonly System.Reflection.PropertyInfo _property;

    private Acc(System.Reflection.FieldInfo field, System.Reflection.PropertyInfo property)
    {
        _field = field;
        _property = property;
    }

    /// <summary>The member, or null when the type has neither a field nor a property of that name.</summary>
    internal static Acc Of(System.Type type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name))
        {
            return null;
        }

        for (var t = type; t != null; t = t.BaseType)
        {
            var field = t.GetField(name, All | System.Reflection.BindingFlags.DeclaredOnly);
            if (field != null && !field.Name.StartsWith("NativeFieldInfoPtr_"))
            {
                return new Acc(field, null);
            }

            var property = t.GetProperty(name, All | System.Reflection.BindingFlags.DeclaredOnly);
            if (property != null && property.GetIndexParameters().Length == 0)
            {
                return new Acc(null, property);
            }
        }

        return null;
    }

    internal System.Type FieldType => _field?.FieldType ?? _property.PropertyType;

    internal object GetValue(object target) => _field != null ? _field.GetValue(target) : _property.GetValue(target);

    internal void SetValue(object target, object value)
    {
        if (_field != null)
        {
            _field.SetValue(target, value);
        }
        else if (_property.CanWrite)
        {
            _property.SetValue(target, value);
        }
    }
}
