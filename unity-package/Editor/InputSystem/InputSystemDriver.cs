using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace UnityMcp
{
    [InitializeOnLoad]
    internal class InputSystemDriver : IPlaytestInput
    {
        static InputSystemDriver() => Playtest.Input = new InputSystemDriver();

        private Keyboard keyboard;
        private Mouse mouse;
        private Vector2 mousePosition;
        private InputSettings.BackgroundBehavior previousBackground;
        private InputSettings.EditorInputBehaviorInPlayMode previousEditor;

        public void Begin()
        {
            var settings = InputSystem.settings;
            previousBackground = settings.backgroundBehavior;
            previousEditor = settings.editorInputBehaviorInPlayMode;
            // Without these, input is dropped as soon as the game view loses focus.
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            settings.editorInputBehaviorInPlayMode =
                InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            mouse = Mouse.current ?? InputSystem.AddDevice<Mouse>();
            mousePosition = mouse.position.ReadValue();
        }

        public void SetKeys(IReadOnlyList<string> keys) =>
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys.Select(Parse).ToArray()));

        public void SetMouse(Vector2 position, bool left, bool right)
        {
            var state = new MouseState { position = position, delta = position - mousePosition }
                .WithButton(MouseButton.Left, left)
                .WithButton(MouseButton.Right, right);
            mousePosition = position;
            InputSystem.QueueStateEvent(mouse, state);
        }

        public void End()
        {
            SetKeys(Array.Empty<string>());
            SetMouse(mousePosition, false, false);
            InputSystem.settings.backgroundBehavior = previousBackground;
            InputSystem.settings.editorInputBehaviorInPlayMode = previousEditor;
        }

        private static Key Parse(string name)
        {
            // Enum.TryParse would read "1" as the enum's numeric value.
            if (name.Length == 1 && char.IsDigit(name[0])) name = "Digit" + name;
            if (!char.IsDigit(name[0]) && Enum.TryParse<Key>(name, true, out var key) && key != Key.None) return key;
            throw new CommandException($"Unknown key \"{name}\". Use Input System names such as w, space, leftArrow, leftShift, 1.");
        }
    }
}
