using AgentTerm_App;

internal static class WindowPlacementChecks
{
    private static readonly Display Laptop = new(new PixelRect(0, 0, 1920, 1040), 1);
    private static readonly Display Right = new(new PixelRect(1920, 0, 3840, 2080), 2);
    private static readonly SavedWindow Saved = new(100, 80, 1000, 700, 1, false);

    public static void Run()
    {
        CheckDefault();
        CheckRestore();
        CheckMissingDisplay();
        CheckCascade();
        CheckStore();
    }

    private static void CheckDefault()
    {
        ExpectDefault(100, 80, Laptop, new(100, 80, 1040, 760), "A new window should open where Windows put it.");
        ExpectDefault(2000, 80, Right, new(2000, 80, 2080, 1520), "A new window should keep its DIP size on a scaled screen.");
        ExpectDefault(1200, 500, Laptop, new(880, 280, 1040, 760), "A new window should not hang off the screen.");
        ExpectDefault(100, 80, new(new(0, 0, 1920, 1020), 1.5), new(100, 0, 1560, 1020),
            "A new window should shrink to a screen too small for its DIP size.");
    }

    private static void CheckRestore()
    {
        Expect(Saved, [Laptop, Right], [], new(100, 80, 1000, 700), "A window on a connected screen should keep its bounds.");
        Expect(Saved with { X = 2000, Scale = 2 }, [Laptop, Right], [], new(2000, 80, 2000, 1400),
            "A window should keep its DIP size on a scaled screen.");
        Expect(Saved with { X = -7, Y = 0 }, [Laptop], [], new(-7, 0, 1000, 700),
            "A snapped window's invisible border may sit outside the screen.");
        Expect(Saved with { X = 1100 }, [Laptop], [], new(1100, 80, 1000, 700),
            "A window partly off screen should stay put while it can be dragged.");
        Expect(Saved with { X = -1500 }, [new(new(-1920, 0, 1920, 1040), 1), Laptop], [], new(-1500, 80, 1000, 700),
            "Screens left of the primary screen have negative coordinates.");
    }

    private static void CheckMissingDisplay()
    {
        Expect(Saved with { X = 2000, Scale = 2 }, [Laptop], [], new(920, 80, 1000, 700),
            "A window from a disconnected scaled screen should move to the closest screen at the same DIP size.");
        Expect(Saved with { X = 2000, Width = 3000, Height = 1800, Maximized = true }, [Laptop], [], new(0, 0, 1920, 1040),
            "A window larger than the remaining screen should shrink to fit.");
        Expect(Saved with { X = 1890 }, [Laptop], [], new(920, 80, 1000, 700), "A sliver of title bar is not enough to drag.");
        Expect(Saved with { X = -850 }, [Laptop], [], new(0, 80, 1000, 700), "Showing only the title bar buttons is not enough to drag.");
        Expect(Saved with { Y = -300 }, [Laptop], [], new(100, 0, 1000, 700), "A window with its title bar above the screen should come back.");
        Expect(Saved with { X = 9000 }, [Laptop, Right], [], new(1920 + 3840 - 2000, 80, 2000, 1400), "The closest screen should win.");
        Expect(Saved with { X = 1940, Width = 200 }, [Laptop], [], new(1720, 80, 200, 700),
            "A window too narrow for the drag gap should come back when it is off screen.");
        Expect(Saved with { X = 1000, Width = 200 }, [Laptop], [], new(1000, 80, 200, 700), "A narrow window on screen should stay put.");
    }

    private static void CheckCascade()
    {
        PixelRect first = new(100, 80, 1000, 700);
        Expect(Saved, [Laptop], [first with { X = 101 }], first, "A window elsewhere should not shift this one.");
        Expect(Saved, [Laptop], [first], new(130, 110, 1000, 700), "A second window should step off the first.");
        Expect(Saved, [Laptop], [new(130, 110, 900, 600), first], new(160, 140, 1000, 700), "A third window should pass both.");
        Expect(Saved with { X = 2000, Scale = 2 }, [Laptop, Right], [new(2000, 80, 2000, 1400)], new(2060, 140, 2000, 1400),
            "The step should scale with the screen.");
        Expect(Saved with { X = 920, Y = 340 }, [Laptop], [new(920, 340, 1000, 700)], new(0, 0, 1000, 700),
            "A step past the corner should wrap to the work area's origin.");
        Expect(Saved with { X = 0, Y = 0, Height = 1040 }, [Laptop], [new(0, 0, 1000, 1040)], new(30, 0, 1000, 1040),
            "A full-height window should step sideways only.");
        Expect(Saved with { X = 0, Y = 0, Width = 1920, Height = 1040 }, [Laptop], [new(0, 0, 1920, 1040)], new(0, 0, 1920, 1040),
            "A window that fills the screen has nowhere to step.");
        Expect(Saved with { X = -850, Width = 3000 }, [Laptop], [new(-850, 80, 3000, 700)], new(0, 110, 1920, 700),
            "A window wider than the screen should stay draggable after a step.");
        Expect(Saved with { X = -2700, Width = 3000 }, [Laptop], [new(-2700, 80, 3000, 700)], new(0, 110, 1920, 700),
            "Shrinking a stepped window should not leave it off the left edge.");
    }

    private static void CheckStore()
    {
        var directory = Path.Combine(Path.GetTempPath(), "agent-term-state-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "state.json");
        try
        {
            var store = new WindowStateStore(path);
            Assert(store.Load() is null, "Missing state should load as nothing.");
            var window = new SavedWindow(-1200, 40, 1040.5, 760, 1.5, true);
            store.Save(window);
            Assert(new WindowStateStore(path).Load() == window, "Window state should survive restart.");
            Assert(Directory.GetFiles(directory).Length == 1, "Saving should leave no staging file.");
            new WindowStateStore(path).Save(window with { X = 9 });
            store.Save(window);
            Assert(store.Load() == window, "The last copy to save should win, even with bounds it saved before.");
            using (new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                store.Save(window with { X = 7 });
                Assert(store.Load() == window with { X = 7 }, "A copy in the middle of saving should not block another one.");
            }
            File.Delete(path + ".tmp");

            foreach (var bad in (string[])["", "{", "null", "[]", """{"Version":1}""",
                """{"Version":2,"MainWindow":{"X":1,"Y":1,"Width":800,"Height":600,"Scale":1,"Maximized":false}}""",
                """{"Version":1,"MainWindow":{"X":1,"Y":1,"Width":0,"Height":600,"Scale":1}}""",
                """{"Version":1,"MainWindow":{"X":2147483647,"Y":1,"Width":800,"Height":600,"Scale":1}}""",
                """{"Version":1,"MainWindow":{"X":1,"Y":1,"Width":800,"Height":600}}"""])
            {
                File.WriteAllText(path, bad);
                Assert(new WindowStateStore(path).Load() is null, $"Unusable state should be ignored: {bad}");
            }

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert(new WindowStateStore(path).Load() is null, "Locked state should be ignored.");
                store.Save(window);
            }
            Assert(Directory.GetFiles(directory).Length == 1, "A failed save should leave no staging file.");
            store.Save(window);
            Assert(store.Load() == window, "Saving should work again after a failure.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static void ExpectDefault(int x, int y, Display display, PixelRect expected, string message)
    {
        var actual = WindowPlacementPolicy.Default(x, y, display);
        Assert(actual == expected, $"{message} Expected {expected}, got {actual}.");
    }

    private static void Expect(SavedWindow saved, Display[] displays, PixelRect[] occupied, PixelRect expected, string message)
    {
        var actual = WindowPlacementPolicy.Resolve(saved, displays, occupied);
        Assert(actual == expected, $"{message} Expected {expected}, got {actual}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
