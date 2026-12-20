// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.ImGuiCredentialPopups.Test;

using System.Numerics;
using Hexa.NET.ImGui;
using ktsu.CredentialCache;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests that a token or username pasted together with surrounding whitespace, such as the line
/// ending copied from a terminal, comes back trimmed, while the password is left as pasted.
/// </summary>
/// <remarks>
/// These drive a headless ImGui context, as <see cref="CredentialEnterTests"/> does, and paste with
/// Ctrl+V so the text goes through the single-line field's own line-break handling, which turns a
/// pasted line break into a space.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class CredentialPasteTests
{
	private ImGuiContextPtr context;

	/// <summary>
	/// Creates a fresh headless ImGui context with a display and keyboard navigation.
	/// </summary>
	[TestInitialize]
	public void CreateContext()
	{
		context = ImGui.CreateContext();
		ImGui.SetCurrentContext(context);
		ImGuiIOPtr io = ImGui.GetIO();
		io.DisplaySize = new Vector2(800, 600);
		io.DeltaTime = 1f / 60f;
		io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;
		io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
		// ImGui defaults this on for Apple builds, where it moves the paste shortcut from Ctrl+V to
		// Cmd+V. Turning it off makes the Ctrl+V these tests send paste on every platform.
		io.ConfigMacOSXBehaviors = false;
		unsafe
		{
			// Keep the test from writing an imgui.ini into the working directory.
			io.IniFilename = null;
		}
	}

	/// <summary>
	/// Destroys the context created for the test.
	/// </summary>
	[TestCleanup]
	public void DestroyContext() => ImGui.DestroyContext(context);

	private static bool Frames(CredentialPopup popup, int count)
	{
		bool open = true;
		for (int i = 0; i < count; i++)
		{
			ImGui.NewFrame();
			open = popup.ShowIfOpen();
			ImGui.Render();
		}

		return open;
	}

	private static bool Press(CredentialPopup popup, ImGuiKey key)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		io.AddKeyEvent(key, true);
		bool open = Frames(popup, 1);
		io.AddKeyEvent(key, false);
		return Frames(popup, 2) && open;
	}

	private static void Paste(CredentialPopup popup, string clipboard)
	{
		ImGui.SetClipboardText(clipboard);
		ImGuiIOPtr io = ImGui.GetIO();
		io.AddKeyEvent(ImGuiKey.ModCtrl, true);
		Assert.IsTrue(Frames(popup, 1), "Holding Ctrl must not close the popup.");
		io.AddKeyEvent(ImGuiKey.V, true);
		Assert.IsTrue(Frames(popup, 1), "Ctrl+V must not close the popup.");
		io.AddKeyEvent(ImGuiKey.V, false);
		io.AddKeyEvent(ImGuiKey.ModCtrl, false);
		Assert.IsTrue(Frames(popup, 2), "Releasing Ctrl+V must not close the popup.");
	}

	/// <summary>
	/// A token pasted with a line ending or surrounding spaces is returned without them.
	/// </summary>
	/// <param name="clipboard">The text on the clipboard.</param>
	[TestMethod]
	[DataRow("tok\n")]
	[DataRow("tok\r\n")]
	[DataRow(" tok ")]
	public void PastedTokenIsTrimmed(string clipboard)
	{
		// Arrange
		TokenPopup popup = new();
		Credential? confirmed = null;
		popup.Open("GitHub", "Personal access token", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, clipboard);
		Assert.IsTrue(popup.token.Contains("tok", StringComparison.Ordinal), "Precondition: the paste reached the field.");
		Assert.AreNotEqual("tok", popup.token, "Precondition: the field holds the whitespace that was pasted.");

		// Act
		bool open = Press(popup, ImGuiKey.Enter);

		// Assert
		Assert.IsFalse(open, "Enter should close the popup.");
		Assert.IsNotNull(confirmed, "Enter should confirm.");
		Assert.AreEqual("tok", ((CredentialWithToken)confirmed).Token.WeakString);
	}

	/// <summary>
	/// A username pasted with a line ending or surrounding spaces is returned without them, and the
	/// password keeps the spaces it was typed with.
	/// </summary>
	/// <param name="clipboard">The text on the clipboard.</param>
	[TestMethod]
	[DataRow("user\n")]
	[DataRow("user\r\n")]
	[DataRow(" user ")]
	public void PastedUsernameIsTrimmedAndPasswordIsNot(string clipboard)
	{
		// Arrange
		UsernamePasswordPopup popup = new();
		Credential? confirmed = null;
		popup.Open("Azure DevOps", "Sign in", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, clipboard);
		Assert.IsTrue(popup.username.Contains("user", StringComparison.Ordinal), "Precondition: the paste reached the field.");
		Assert.AreNotEqual("user", popup.username, "Precondition: the field holds the whitespace that was pasted.");
		Assert.IsTrue(Press(popup, ImGuiKey.Enter), "Enter in the username field must not close the popup.");
		Paste(popup, " pass ");

		// Act
		bool open = Press(popup, ImGuiKey.Enter);

		// Assert
		Assert.IsFalse(open, "Enter in the password field should close the popup.");
		Assert.IsNotNull(confirmed, "Enter in the password field should confirm.");
		CredentialWithUsernamePassword pair = (CredentialWithUsernamePassword)confirmed;
		Assert.AreEqual("user", pair.Username.WeakString);
		Assert.AreEqual(" pass ", pair.Password.WeakString, "A password may legitimately start or end with a space.");
	}

	/// <summary>
	/// A token one byte over <see cref="CredentialPopup.MaxCredentialLength"/> doesn't fit the field,
	/// so ImGui inserts none of it. The popup must say so and refuse to confirm, rather than let
	/// Enter or OK submit the empty field.
	/// </summary>
	/// <param name="pressOk">Whether to confirm with the OK button rather than Enter.</param>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void AnOverLimitTokenPasteIsReportedAndNotConfirmed(bool pressOk)
	{
		// Arrange
		TokenPopup popup = new();
		Credential? confirmed = null;
		popup.Open("GitHub", "Personal access token", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, new string('a', CredentialPopup.MaxCredentialLength + 1));
		Assert.AreEqual(string.Empty, popup.token, "Precondition: ImGui rejected the whole paste.");

		// Act
		bool open = pressOk ? ClickOk(popup) : Press(popup, ImGuiKey.Enter);

		// Assert
		Assert.IsTrue(popup.PasteTooLong, "The rejected paste should be reported.");
		Assert.IsTrue(open, "The popup should stay open.");
		Assert.IsNull(confirmed, "An empty token must not be confirmed.");
	}

	/// <summary>
	/// A paste that doesn't fit in the space left after text already in the field is rejected too.
	/// The field keeps only what was there, so confirming would submit a partial password.
	/// </summary>
	[TestMethod]
	public void AnOverLimitPasswordPasteAfterExistingTextIsReportedAndNotConfirmed()
	{
		// Arrange
		UsernamePasswordPopup popup = new();
		Credential? confirmed = null;
		popup.Open("Azure DevOps", "Sign in", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, "user");
		Assert.IsTrue(Press(popup, ImGuiKey.Enter), "Enter in the username field must not close the popup.");
		Paste(popup, "abc");
		Paste(popup, new string('p', CredentialPopup.MaxCredentialLength - 2));
		Assert.AreEqual("abc", popup.password, "Precondition: ImGui rejected the whole paste.");

		// Act
		bool open = Press(popup, ImGuiKey.Enter);

		// Assert
		Assert.IsTrue(popup.PasteTooLong, "The rejected paste should be reported.");
		Assert.IsTrue(open, "The popup should stay open.");
		Assert.IsNull(confirmed, "A partial password must not be confirmed.");
	}

	/// <summary>
	/// Once the user edits the field after a rejected paste, the message goes away and the popup
	/// confirms what the field holds.
	/// </summary>
	[TestMethod]
	public void EditingAfterAnOverLimitPasteClearsTheReport()
	{
		// Arrange
		TokenPopup popup = new();
		Credential? confirmed = null;
		popup.Open("GitHub", "Personal access token", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, new string('a', CredentialPopup.MaxCredentialLength + 1));
		Assert.IsTrue(popup.PasteTooLong, "Precondition: the rejected paste is reported.");

		// Act
		Paste(popup, "tok");

		// Assert
		Assert.IsFalse(popup.PasteTooLong, "A paste that fits should clear the report.");
		Assert.IsFalse(Press(popup, ImGuiKey.Enter), "Enter should close the popup.");
		Assert.IsNotNull(confirmed, "Enter should confirm.");
		Assert.AreEqual("tok", ((CredentialWithToken)confirmed).Token.WeakString);
	}

	/// <summary>
	/// Editing the username after a paste into the password was rejected leaves the report in place,
	/// because the password still holds only what was there before the paste (ktsu-dev/ImGuiCredentialPopups#221).
	/// </summary>
	[TestMethod]
	public void EditingAnotherFieldAfterAnOverLimitPasteKeepsTheReport()
	{
		// Arrange
		UsernamePasswordPopup popup = new();
		Credential? confirmed = null;
		popup.Open("Azure DevOps", "Sign in", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, "usr");
		Assert.IsTrue(Press(popup, ImGuiKey.Enter), "Enter in the username field must not close the popup.");
		Paste(popup, "abc");
		Paste(popup, new string('p', CredentialPopup.MaxCredentialLength - 2));
		Assert.IsTrue(popup.PasteTooLong, "Precondition: the rejected paste is reported.");
		ShiftPress(popup, ImGuiKey.Tab);
		Assert.IsTrue(Press(popup, ImGuiKey.End), "End must not close the popup.");

		// Act
		ImGui.GetIO().AddInputCharacter('1');
		Assert.IsTrue(Frames(popup, 2), "Typing must not close the popup.");

		// Assert
		Assert.AreEqual("usr1", popup.username, $"Precondition: the username was edited (password is '{popup.password}').");
		Assert.IsTrue(popup.PasteTooLong, "Editing another field should not clear the report.");
		bool open = Press(popup, ImGuiKey.Enter) && Press(popup, ImGuiKey.Enter);
		Assert.IsTrue(open, "The popup should stay open.");
		Assert.IsTrue(ClickOk(popup), "OK should not close the popup.");
		Assert.IsNull(confirmed, "A partial password must not be confirmed.");
	}

	/// <summary>
	/// A paste of exactly <see cref="CredentialPopup.MaxCredentialLength"/> bytes still fits, is not
	/// reported, and confirms with Enter or OK. The OK case also shows that <see cref="ClickOk"/>
	/// reaches the button, which the over-limit test relies on.
	/// </summary>
	/// <param name="pressOk">Whether to confirm with the OK button rather than Enter.</param>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void APasteAtTheLimitIsNotReported(bool pressOk)
	{
		// Arrange
		TokenPopup popup = new();
		Credential? confirmed = null;
		string secret = new('a', CredentialPopup.MaxCredentialLength);
		popup.Open("GitHub", "Personal access token", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");

		// Act
		Paste(popup, secret);

		// Assert
		Assert.IsFalse(popup.PasteTooLong, "A paste that fits should not be reported.");
		Assert.IsFalse(pressOk ? ClickOk(popup) : Press(popup, ImGuiKey.Enter), "Confirming should close the popup.");
		Assert.IsNotNull(confirmed, "The popup should confirm.");
		Assert.AreEqual(secret, ((CredentialWithToken)confirmed).Token.WeakString);
	}

	/// <summary>
	/// ImGui drops a carriage return and turns a line feed into a space before it inserts a paste
	/// into a single-line field, so a paste is measured after that filter. Text whose raw clipboard
	/// is over the limit but whose filtered text fits is inserted, not reported (ktsu-dev/ImGuiCredentialPopups#233).
	/// </summary>
	/// <param name="lines">How many lines the clipboard holds.</param>
	/// <param name="lineLength">How many characters each line holds before its CRLF.</param>
	[TestMethod]
	[DataRow(1, CredentialPopup.MaxCredentialLength - 1)] // a 4095-byte token copied with its CRLF
	[DataRow(100, 39)] // a 4100-byte CRLF block that filters to 4000 bytes
	public void ACrlfPasteThatFitsOnceFilteredIsInserted(int lines, int lineLength)
	{
		// Arrange
		TokenPopup popup = new();
		popup.Open("GitHub", "Personal access token", _ => { });
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		string line = new('a', lineLength);
		string clipboard = string.Concat(Enumerable.Repeat(line + "\r\n", lines));
		Assert.IsGreaterThan(CredentialPopup.MaxCredentialLength, clipboard.Length, "Precondition: the raw clipboard is over the limit.");

		// Act
		Paste(popup, clipboard);

		// Assert
		Assert.IsFalse(popup.PasteTooLong, "A paste that fits once ImGui filters it should not be reported.");
		Assert.AreEqual(string.Concat(Enumerable.Repeat(line + " ", lines)), popup.token);
	}

	/// <summary>
	/// A paste still over the limit once ImGui has filtered it is still rejected and reported.
	/// </summary>
	[TestMethod]
	public void ACrlfPasteStillOverTheLimitOnceFilteredIsReported()
	{
		// Arrange
		TokenPopup popup = new();
		popup.Open("GitHub", "Personal access token", _ => { });
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");

		// Act: 4096 characters and a space after filtering, one byte over.
		Paste(popup, new string('a', CredentialPopup.MaxCredentialLength) + "\r\n");

		// Assert
		Assert.IsTrue(popup.PasteTooLong, "A paste over the limit after filtering should be reported.");
		Assert.AreEqual(string.Empty, popup.token);
	}

	/// <summary>
	/// A paste of nothing but control characters is ignored by ImGui, so it is not a paste to report
	/// or reject, however long it is.
	/// </summary>
	[TestMethod]
	public void APasteOfOnlyControlCharactersIsNotReported()
	{
		// Arrange
		TokenPopup popup = new();
		popup.Open("GitHub", "Personal access token", _ => { });
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, "tok");

		// Act
		Paste(popup, new string('\r', CredentialPopup.MaxCredentialLength + 1));

		// Assert
		Assert.IsFalse(popup.PasteTooLong, "ImGui ignores a paste with nothing left after filtering.");
		Assert.AreEqual("tok", popup.token);
	}

	/// <summary>
	/// Pasting an over-limit token over a selection is rejected as a whole, as it is with nothing
	/// selected, but ImGui has already deleted the selection by then, so the field changes. The paste
	/// must still be reported, the selected text put back, and nothing confirmed.
	/// </summary>
	/// <param name="pressOk">Whether to confirm with the OK button rather than Enter.</param>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void AnOverLimitTokenPasteOverASelectionIsReportedAndNotConfirmed(bool pressOk)
	{
		// Arrange
		TokenPopup popup = new();
		Credential? confirmed = null;
		popup.Open("GitHub", "Personal access token", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, "ghp_existing");
		Chord(popup, ImGuiKey.A);

		// Act
		Paste(popup, new string('a', CredentialPopup.MaxCredentialLength + 1));
		bool open = pressOk ? ClickOk(popup) : Press(popup, ImGuiKey.Enter);

		// Assert
		Assert.IsTrue(popup.PasteTooLong, "The rejected paste should be reported.");
		Assert.IsTrue(open, "The popup should stay open.");
		Assert.IsNull(confirmed, "Nothing should be confirmed.");
		Assert.AreEqual("ghp_existing", popup.token, "The selected text should be put back.");
	}

	/// <summary>
	/// The same over a partial selection: the text outside the selection still counts against the
	/// limit, and the selected part is put back rather than lost.
	/// </summary>
	[TestMethod]
	public void AnOverLimitPasswordPasteOverAPartialSelectionIsReportedAndNotConfirmed()
	{
		// Arrange
		UsernamePasswordPopup popup = new();
		Credential? confirmed = null;
		popup.Open("Azure DevOps", "Sign in", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, "user");
		Assert.IsTrue(Press(popup, ImGuiKey.Enter), "Enter in the username field must not close the popup.");
		Paste(popup, "oldpass");
		ShiftPress(popup, ImGuiKey.LeftArrow);
		ShiftPress(popup, ImGuiKey.LeftArrow);

		// Act: "ss" is selected, so 4091 bytes fit and 4092 do not.
		Paste(popup, new string('p', CredentialPopup.MaxCredentialLength - 4));
		bool open = Press(popup, ImGuiKey.Enter);

		// Assert
		Assert.IsTrue(popup.PasteTooLong, "The rejected paste should be reported.");
		Assert.IsTrue(open, "The popup should stay open.");
		Assert.IsNull(confirmed, "A partial password must not be confirmed.");
		Assert.AreEqual("oldpass", popup.password, "The selected text should be put back.");
	}

	/// <summary>
	/// A paste over a selection has the selection's room as well as the space left after the field's
	/// text. Pasting a token over 2048 bytes over a selection of the same token goes in, so it must
	/// not be reported and the popup must confirm it.
	/// </summary>
	[TestMethod]
	public void RepastingALongTokenOverItsSelectionIsNotReported()
	{
		// Arrange
		TokenPopup popup = new();
		Credential? confirmed = null;
		string secret = new('a', 3000);
		popup.Open("GitHub", "Personal access token", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, secret);
		Assert.IsFalse(popup.PasteTooLong, "Precondition: the first paste fits.");
		Chord(popup, ImGuiKey.A);

		// Act
		Paste(popup, secret);

		// Assert
		Assert.IsFalse(popup.PasteTooLong, "A paste that went in should not be reported.");
		Assert.IsFalse(Press(popup, ImGuiKey.Enter), "Enter should close the popup.");
		Assert.IsNotNull(confirmed, "Enter should confirm.");
		Assert.AreEqual(secret, ((CredentialWithToken)confirmed).Token.WeakString);
	}

	/// <summary>
	/// A paste over a selection that fits only because the selection makes room goes in and is not
	/// reported.
	/// </summary>
	[TestMethod]
	public void APasteThatFitsOnlyInPlaceOfTheSelectionIsNotReported()
	{
		// Arrange
		TokenPopup popup = new();
		Credential? confirmed = null;
		string secret = new('b', CredentialPopup.MaxCredentialLength);
		popup.Open("GitHub", "Personal access token", c => confirmed = c);
		Assert.IsTrue(Frames(popup, 2), "Precondition: the popup is showing.");
		Paste(popup, "ghp_existing");
		Chord(popup, ImGuiKey.A);

		// Act
		Paste(popup, secret);

		// Assert
		Assert.IsFalse(popup.PasteTooLong, "A paste that went in should not be reported.");
		Assert.AreEqual(secret, popup.token, "Precondition: the paste replaced the selection.");
		Assert.IsFalse(Press(popup, ImGuiKey.Enter), "Enter should close the popup.");
		Assert.IsNotNull(confirmed, "Enter should confirm.");
		Assert.AreEqual(secret, ((CredentialWithToken)confirmed).Token.WeakString);
	}

	/// <summary>
	/// Presses a key with Ctrl held, such as Ctrl+A to select all.
	/// </summary>
	private static void Chord(CredentialPopup popup, ImGuiKey key) => WithModifier(popup, ImGuiKey.ModCtrl, key);

	/// <summary>
	/// Presses a key with Shift held, such as Shift+Left to extend the selection.
	/// </summary>
	private static void ShiftPress(CredentialPopup popup, ImGuiKey key) => WithModifier(popup, ImGuiKey.ModShift, key);

	private static void WithModifier(CredentialPopup popup, ImGuiKey modifier, ImGuiKey key)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		io.AddKeyEvent(modifier, true);
		Assert.IsTrue(Frames(popup, 1), "Holding a modifier must not close the popup.");
		io.AddKeyEvent(key, true);
		Assert.IsTrue(Frames(popup, 1), "The chord must not close the popup.");
		io.AddKeyEvent(key, false);
		io.AddKeyEvent(modifier, false);
		Assert.IsTrue(Frames(popup, 2), "Releasing the chord must not close the popup.");
	}

	/// <summary>
	/// Clicks the OK button by moving the mouse onto it and pressing the left button.
	/// </summary>
	private static bool ClickOk(CredentialPopup popup)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		Vector2 okCenter = popup.OkButtonCenter;
		io.AddMousePosEvent(okCenter.X, okCenter.Y);
		Assert.IsTrue(Frames(popup, 1), "Moving the mouse must not close the popup.");
		io.AddMouseButtonEvent(0, true);
		bool open = Frames(popup, 1);
		io.AddMouseButtonEvent(0, false);
		return Frames(popup, 2) && open;
	}
}
