// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.ImGuiCredentialPopups.Test;

using System.Numerics;
using Hexa.NET.ImGui;
using ktsu.CredentialCache;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests that two popup instances requested at once are shown one after the other, rather than the
/// second pushing the first out of ImGui's popup stack (ktsu-dev/ImGuiCredentialPopups#216).
/// </summary>
/// <remarks>
/// Every instance's modal opens at the root of ImGui's popup stack, where <c>OpenPopup</c> replaces
/// whatever is already open. These drive a headless ImGui context, as <see cref="CredentialReopenTests"/>
/// does, calling <see cref="CredentialPopup.ShowIfOpen"/> on both instances every frame the way a host does.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class CredentialQueueTests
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

	// Runs frames that show both popups, and returns whether each is open after the last one.
	private static (bool A, bool B) Frames(CredentialPopup a, CredentialPopup b, int count)
	{
		(bool A, bool B) open = (false, false);
		for (int i = 0; i < count; i++)
		{
			ImGui.NewFrame();
			open = (a.ShowIfOpen(), b.ShowIfOpen());
			ImGui.Render();
		}

		return open;
	}

	private static void Type(CredentialPopup a, CredentialPopup b, string text)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		foreach (char c in text)
		{
			io.AddInputCharacter(c);
		}

		_ = Frames(a, b, 2);
	}

	private static void PressEnter(CredentialPopup a, CredentialPopup b)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		io.AddKeyEvent(ImGuiKey.Enter, true);
		_ = Frames(a, b, 1);
		io.AddKeyEvent(ImGuiKey.Enter, false);
		_ = Frames(a, b, 2);
	}

	private static string TokenOf(Credential credential) =>
		((CredentialWithToken)credential).Token.WeakString;

	/// <summary>
	/// Two instances opened in the same frame are both shown, one after the other, and each
	/// <c>onConfirm</c> receives its own value.
	/// </summary>
	[TestMethod]
	public void TwoPopupsOpenedTogetherAreShownInTurn()
	{
		// Arrange
		TokenPopup a = new();
		TokenPopup b = new();
		Credential? fromA = null;
		Credential? fromB = null;

		// Act -- both requests arrive before either is drawn
		a.Open("GitHub", "GitHub token", c => fromA = c);
		b.Open("NuGet", "NuGet token", c => fromB = c);
		(bool aOpen, bool bOpen) = Frames(a, b, 3);

		// Assert -- the first request is the one showing, and the second is still waiting for it
		Assert.IsTrue(aOpen, "The first request must keep showing.");
		Assert.IsTrue(bOpen, "The second request must still be outstanding while it waits.");
		Type(a, b, "ghp_a");
		Assert.AreEqual("ghp_a", a.token, "Typing goes to the request that is showing.");
		Assert.AreEqual(string.Empty, b.token, "The waiting request must not receive what is typed.");
		PressEnter(a, b);
		Assert.IsNotNull(fromA, "The first request's callback should be called.");
		Assert.AreEqual("ghp_a", TokenOf(fromA));
		Assert.IsNull(fromB, "The second request has not been answered yet.");

		(aOpen, bOpen) = Frames(a, b, 3);
		Assert.IsFalse(aOpen, "The first request is finished.");
		Assert.IsTrue(bOpen, "The second request should be shown once the first closes.");
		Type(a, b, "nuget_b");
		PressEnter(a, b);
		Assert.IsNotNull(fromB, "The second request's callback should be called.");
		Assert.AreEqual("nuget_b", TokenOf(fromB));
		Assert.AreEqual("ghp_a", TokenOf(fromA), "The first callback must not be called again.");
		Assert.AreEqual((false, false), Frames(a, b, 2), "Both requests are finished.");
	}

	/// <summary>
	/// Opening a second instance while the user is typing in the first doesn't discard the first
	/// one's input or callback.
	/// </summary>
	[TestMethod]
	public void OpeningAnotherPopupWhileTypingKeepsTheFirstRequest()
	{
		// Arrange -- request A is showing and the user is part way through typing
		TokenPopup a = new();
		TokenPopup b = new();
		Credential? fromA = null;
		Credential? fromB = null;
		a.Open("GitHub", "GitHub token", c => fromA = c);
		_ = Frames(a, b, 2);
		Type(a, b, "ghp_x");

		// Act -- background code asks for a second token
		b.Open("NuGet", "NuGet token", c => fromB = c);
		(bool aOpen, bool bOpen) = Frames(a, b, 3);

		// Assert
		Assert.IsTrue(aOpen, "The request being typed into must stay showing.");
		Assert.IsTrue(bOpen, "The new request waits its turn.");
		Assert.AreEqual("ghp_x", a.token, "What the user typed must be kept.");
		Type(a, b, "yz");
		PressEnter(a, b);
		Assert.IsNotNull(fromA, "The first request's callback should be called.");
		Assert.AreEqual("ghp_xyz", TokenOf(fromA));

		_ = Frames(a, b, 3);
		Type(a, b, "nuget");
		PressEnter(a, b);
		Assert.IsNotNull(fromB, "The second request's callback should be called once it is shown.");
		Assert.AreEqual("nuget", TokenOf(fromB));
	}

	/// <summary>
	/// A callback that rejects the value and reopens its popup to ask again keeps its place in front
	/// of a request that is waiting.
	/// </summary>
	[TestMethod]
	public void AReopenFromInsideOnConfirmStaysAheadOfAWaitingRequest()
	{
		// Arrange -- A's first answer is rejected and A asks again, while B waits
		TokenPopup a = new();
		TokenPopup b = new();
		List<string> fromA = [];
		Credential? fromB = null;
		void OnConfirmA(Credential c)
		{
			fromA.Add(TokenOf(c));
			if (fromA.Count == 1)
			{
				a.Open("GitHub", "That token was rejected, try again", OnConfirmA);
			}
		}

		a.Open("GitHub", "GitHub token", OnConfirmA);
		b.Open("NuGet", "NuGet token", c => fromB = c);
		_ = Frames(a, b, 2);
		Type(a, b, "bad");
		PressEnter(a, b);

		// Act
		_ = Frames(a, b, 2);
		Type(a, b, "good");
		PressEnter(a, b);

		// Assert
		Assert.HasCount(2, fromA, "The retry goes to A before B is shown.");
		Assert.AreEqual("bad", fromA[0]);
		Assert.AreEqual("good", fromA[1]);
		Assert.IsNull(fromB, "B is shown only once A has finished.");
		_ = Frames(a, b, 3);
		Type(a, b, "nuget");
		PressEnter(a, b);
		Assert.IsNotNull(fromB, "B should be shown after A's retry.");
		Assert.AreEqual("nuget", TokenOf(fromB));
	}

	/// <summary>
	/// A request left showing when its ImGui context went away does not hold up a request made in a
	/// new context.
	/// </summary>
	[TestMethod]
	public void APopupLeftOpenInAnEarlierContextDoesNotBlockANewOne()
	{
		// Arrange -- a request is left showing, and its context is destroyed
		TokenPopup abandoned = new();
		abandoned.Open("Old", "Never answered", _ => { });
		ImGui.NewFrame();
		_ = abandoned.ShowIfOpen();
		ImGui.Render();
		ImGui.DestroyContext(context);
		CreateContext();

		// Act
		TokenPopup fresh = new();
		Credential? received = null;
		fresh.Open("GitHub", "GitHub token", c => received = c);
		TokenPopup idle = new();
		_ = Frames(fresh, idle, 2);
		Type(fresh, idle, "tok");
		PressEnter(fresh, idle);

		// Assert
		Assert.IsNotNull(received, "The new request must be shown and answered.");
		Assert.AreEqual("tok", TokenOf(received));
	}
}
