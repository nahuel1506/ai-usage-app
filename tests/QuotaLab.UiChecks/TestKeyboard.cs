using System.Windows.Input;

// Synthetic WPF events must not inherit modifiers held by the person using the desktop.
internal sealed class TestKeyboard : KeyboardDevice
{
    internal static readonly TestKeyboard Plain = new(Key.None);
    internal static readonly TestKeyboard WithCtrl = new(Key.LeftCtrl);
    private readonly Key modifier;

    private TestKeyboard(Key modifier) : base(InputManager.Current) => this.modifier = modifier;

    protected override KeyStates GetKeyStatesFromSystem(Key key) =>
        key != Key.None && key == modifier ? KeyStates.Down : KeyStates.None;
}
