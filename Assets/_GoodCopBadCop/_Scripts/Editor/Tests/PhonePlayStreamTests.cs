using GoodCopBadCop.PhonePlay;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem.LowLevel;

public class PhonePlayStreamTests
{
    [TestCase(-1.5f, -32767)]
    [TestCase(0f, 0)]
    [TestCase(.5f, 16383)]
    [TestCase(1.5f, 32767)]
    public void Audio_ClipsWithoutWrapping(float value, int expected)
    {
        Assert.AreEqual(expected, PhonePlayAudioTap.ToPcm(value));
    }

    [Test]
    public void BrowserAxes_InvertYAndClampTriggers()
    {
        var state = PhonePlayStream.Decode("0,-500,-1000,1000,500,-20,750");
        Assert.AreEqual(new Vector2(-.5f, 1), state.leftStick);
        Assert.AreEqual(new Vector2(1, -.5f), state.rightStick);
        Assert.AreEqual(0, state.leftTrigger);
        Assert.AreEqual(.75f, state.rightTrigger);
    }

    [TestCase(0, GamepadButton.South)]
    [TestCase(2, GamepadButton.West)]
    [TestCase(9, GamepadButton.Start)]
    [TestCase(15, GamepadButton.DpadRight)]
    public void StandardButton_MapsToGamepad(int index, GamepadButton button)
    {
        var state = PhonePlayStream.Decode((1 << index) + ",0,0,0,0,0,0");
        Assert.AreEqual(1u << (int)button, state.buttons);
    }
}
