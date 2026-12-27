using Browsingway.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using System.Numerics;

namespace Browsingway.UI.Windows.SettingsTabs;

internal partial class OverlaySettingsTab
{
	// UI Constants
	private static class UIConstants
	{
		public static readonly Vector4 SectionHeaderColor = new(0.4f, 0.8f, 1f, 1f);
		public static readonly Vector4 DisabledTextColor = new(0.6f, 0.6f, 0.6f, 1f);
		public static readonly Vector4 WarningColor = new(1f, 0.8f, 0f, 1f);
		public static readonly Vector4 EnabledIndicatorColor = new(1f, 0.3f, 0.3f, 1f);
		public static readonly Vector4 DisabledIndicatorColor = new(0.3f, 0.8f, 0.3f, 1f);
		public static readonly Vector4 HelpTextColor = new(0.4f, 0.4f, 0.4f, 1f);
		public static readonly Vector4 SubtleTextColor = new(0.5f, 0.5f, 0.5f, 1f);
		public static readonly Vector4 ModalSubtextColor = new(0.7f, 0.7f, 0.7f, 1f);

		public static float ComboWidth => 150 * ImGuiHelpers.GlobalScale;
		public static float ButtonWidth => 80 * ImGuiHelpers.GlobalScale;
		public static float SmallButtonWidth => 60 * ImGuiHelpers.GlobalScale;
		public static float LargeButtonWidth => 100 * ImGuiHelpers.GlobalScale;
		public static float CheckboxColumnWidth => 120 * ImGuiHelpers.GlobalScale;
		public static float StandardPadding => 10 * ImGuiHelpers.GlobalScale;
		public static float SmallPadding => 5 * ImGuiHelpers.GlobalScale;
	}

	private readonly List<TextEditorWindow> _activeEditors = [];
	private Guid? _pendingDeleteGuid;
	private string? _pendingDeleteName;

	private readonly Configuration _config;
	private readonly OverlayManager _overlayManager;
	private readonly Func<bool> _getActAvailable;
	private readonly ISharedImmediateTexture? _texWarningIcon;

	// Edit state. Additions, deletions and edits only touch this list, _config is not modified until ApplyChanges.
	private readonly List<OverlayEditState> _editStates = [];
	private Guid? _selectedOverlayGuid;
	private Guid? _forceSelectGuid;

	public OverlaySettingsTab(Configuration config, OverlayManager overlayManager, Func<bool> getActAvailable, ISharedImmediateTexture? warningIcon)
	{
		_config = config;
		_texWarningIcon = warningIcon;
		_overlayManager = overlayManager;
		_getActAvailable = getActAvailable;
		RevertChanges();
	}

	#region Public API

	internal List<OverlayEditState> EditStates => _editStates;
	internal Guid? SelectedOverlayGuid => _selectedOverlayGuid;

	public event Action<OverlayConfiguration>? OpenInBrowserRequested;

	/// <summary>
	/// Reloads a single overlay after its config was changed externally. Pending edits to other overlays are kept.
	/// </summary>
	public void RefreshEditState(OverlayConfiguration config)
	{
		_editStates.Find(s => s.Guid == config.Guid)?.LoadFrom(config);
	}

	/// <summary>
	/// Adds a new overlay as a pending edit and selects it.
	/// </summary>
	public void AddSuggestion(OverlayConfiguration config, string pluginName)
	{
		// The same suggestion again, e.g. the user clicked twice. A saved overlay belongs to the user and must not be changed.
		OverlayEditState? state = _editStates.Find(s => s.SuggestedBy == pluginName && s.Name == config.Name && !_config.Overlays.Exists(o => o.Guid == s.Guid));
		if (state == null)
		{
			state = new OverlayEditState { Guid = config.Guid, SuggestedBy = pluginName };
			_editStates.Add(state);
		}

		state.LoadFrom(config);
		_forceSelectGuid = state.Guid;
	}

	public bool IsDirty()
	{
		if (_editStates.Count != _config.Overlays.Count)
			return true;

		foreach (var editState in _editStates)
		{
			var config = _config.Overlays.Find(o => o.Guid == editState.Guid);
			if (config == null || editState.IsDifferentFrom(config))
				return true;
		}

		return false;
	}

	public void ApplyChanges()
	{
		_config.Overlays.RemoveAll(o => !_editStates.Exists(s => s.Guid == o.Guid));

		foreach (var editState in _editStates)
		{
			// Existing objects have to be updated in place, the overlay windows hold references to them
			var config = _config.Overlays.Find(o => o.Guid == editState.Guid);
			if (config == null)
			{
				config = new OverlayConfiguration { Guid = editState.Guid };
				_config.Overlays.Add(config);
			}

			editState.ApplyTo(config);
		}
	}

	public void RevertChanges()
	{
		CloseEditors();
		_selectedOverlayGuid = null;
		_forceSelectGuid = null;
		_editStates.Clear();
		_editStates.AddRange(_config.Overlays.Select(OverlayEditState.FromConfig));
	}

	public void CloseEditors()
	{
		foreach (var editor in _activeEditors)
		{
			editor.IsOpen = false;
		}
		_activeEditors.Clear();
	}

	#endregion

	#region Main Draw

	public void Draw()
	{
		if (ImGui.BeginTabBar("OverlayTabs", ImGuiTabBarFlags.FittingPolicyScroll))
		{
			foreach (var editState in _editStates)
			{
				ImGuiTabItemFlags flags = ImGuiTabItemFlags.None;

				// Select newly created overlay
				if (_forceSelectGuid == editState.Guid)
				{
					flags |= ImGuiTabItemFlags.SetSelected;
					_forceSelectGuid = null;
				}

				bool tabOpen = true;
				if (ImGui.BeginTabItem($"{editState.Name}###{editState.Guid}", ref tabOpen, flags))
				{
					// Close editors when switching overlay tabs
					if (_selectedOverlayGuid != editState.Guid)
					{
						CloseEditors();
					}
					_selectedOverlayGuid = editState.Guid;

					ImGui.BeginChild("OverlaySettings", Vector2.Zero, false);
					RenderOverlaySettings(editState);
					ImGui.EndChild();

					ImGui.EndTabItem();
				}

				if (!tabOpen)
				{
					// Request confirmation before deleting
					_pendingDeleteGuid = editState.Guid;
					_pendingDeleteName = editState.Name;
					ImGui.OpenPopup("Delete Overlay?");
				}
			}

			// Delete confirmation popup
			RenderDeleteConfirmationPopup();

			// Add button
			if (ImGui.TabItemButton("+", ImGuiTabItemFlags.Trailing))
			{
				var newOverlay = OverlayEditState.FromConfig(new OverlayConfiguration());
				_editStates.Add(newOverlay);
				_forceSelectGuid = newOverlay.Guid;
			}
			if (ImGui.IsItemHovered())
				ImGui.SetTooltip("Add new overlay");

			ImGui.EndTabBar();
		}

		if (_editStates.Count == 0)
		{
			ImGuiHelpers.ScaledDummy(20);
			ImGui.TextColored(UIConstants.DisabledTextColor, "Click + to create your first overlay.");
		}

		// Draw active editor windows
		DrawActiveEditors();
	}

	private void RenderOverlaySettings(OverlayEditState state)
	{
		ImGui.PushID(state.Guid.ToString());

		ImGuiHelpers.ScaledDummy(5);

		if (state.SuggestedBy != null && !_config.Overlays.Exists(o => o.Guid == state.Guid))
		{
			ImGui.PushStyleColor(ImGuiCol.Text, UIConstants.WarningColor);
			ImGui.TextWrapped($"{state.SuggestedBy} suggests this overlay. Save it if you want to keep it.");
			ImGui.PopStyleColor();
			ImGuiHelpers.ScaledDummy(5);
		}

		RenderGeneralSection(state);
		RenderRenderingSection(state);
		RenderBehaviorSection(state);
		RenderVisibilitySection(state);
		RenderPositioningSection(state);
		RenderAdvancedSection(state);

		ImGui.PopID();
	}

	#endregion

	#region Section Renderers

	private static void RenderGeneralSection(OverlayEditState state)
	{
		ImGui.Separator();
		ImGui.TextColored(UIConstants.SectionHeaderColor, "General");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		float inputWidth = ImGui.GetContentRegionAvail().X * 0.75f;

		ImGui.Text("Name");
		ImGui.SetNextItemWidth(inputWidth);
		ImGui.InputText("##Name", ref state.Name, 100);
		ImGuiHelpers.ScaledDummy(5);

		ImGui.Text("URL");
		ImGui.SetNextItemWidth(inputWidth);
		ImGui.InputText("##URL", ref state.Url, 1000);
		ImGuiHelpers.ScaledDummy(5);

		ImGui.Unindent();
	}

	private static void RenderRenderingSection(OverlayEditState state)
	{
		ImGui.Separator();
		ImGui.TextColored(UIConstants.SectionHeaderColor, "Rendering");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		ImGui.SliderFloat("Zoom", ref state.Zoom, 10f, 500f, "%.0f%%");
		ImGui.SliderFloat("Opacity", ref state.Opacity, 10f, 100f, "%.0f%%");
		ImGui.SliderInt("Framerate", ref state.Framerate, 1, 144);

		ImGuiHelpers.ScaledDummy(5);

		ImGui.Unindent();
	}

	private static void RenderBehaviorSection(OverlayEditState state)
	{
		ImGui.Separator();
		ImGui.TextColored(UIConstants.SectionHeaderColor, "Behavior");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		float availWidth = ImGui.GetContentRegionAvail().X;
		bool useColumns = availWidth > UIConstants.CheckboxColumnWidth * 2 + 20 * ImGuiHelpers.GlobalScale;
		float columnOffset = useColumns ? availWidth / 2 : 0;

		ImGui.Checkbox("Muted", ref state.Muted);
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Mute audio playback");

		if (useColumns)
			ImGui.SameLine(columnOffset);

		bool isImplicitlyLocked = state.ClickThrough || state.PositionMode == ScreenPositionMode.Fullscreen;
		if (isImplicitlyLocked)
			ImGui.BeginDisabled();
		bool lockedValue = isImplicitlyLocked || state.Locked;
		if (ImGui.Checkbox("Locked", ref lockedValue) && !isImplicitlyLocked)
			state.Locked = lockedValue;
		if (isImplicitlyLocked)
			ImGui.EndDisabled();
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Lock position and size.\nClicks on transparent parts go to the game.");

		ImGui.Checkbox("Click Through", ref state.ClickThrough);
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Pass all mouse input through");

		if (useColumns)
			ImGui.SameLine(columnOffset);

		bool isImplicitlyTypeThrough = state.ClickThrough;
		if (isImplicitlyTypeThrough)
			ImGui.BeginDisabled();
		bool typeThroughValue = isImplicitlyTypeThrough || state.TypeThrough;
		if (ImGui.Checkbox("Type Through", ref typeThroughValue) && !isImplicitlyTypeThrough)
			state.TypeThrough = typeThroughValue;
		if (isImplicitlyTypeThrough)
			ImGui.EndDisabled();
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Pass keyboard input through");

		ImGuiHelpers.ScaledDummy(5);

		ImGui.Unindent();
	}

	private static void RenderVisibilitySection(OverlayEditState state)
	{
		ImGui.Separator();
		ImGui.TextColored(UIConstants.SectionHeaderColor, "Visibility");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		// Base Visibility dropdown
		ImGui.Text("Base Visibility");
		ImGui.SetNextItemWidth(UIConstants.ComboWidth);
		if (ImGui.BeginCombo("##BaseVisibility", state.BaseVisibility.ToString()))
		{
			foreach (var visibility in Enum.GetValues<BaseVisibility>())
			{
				if (ImGui.Selectable(visibility.ToString(), state.BaseVisibility == visibility))
				{
					state.BaseVisibility = visibility;
				}
			}
			ImGui.EndCombo();
		}
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Visible: normal display\nHidden: hidden but still running\nDisabled: completely disabled");

		ImGuiHelpers.ScaledDummy(5);

		// Delegate to the dedicated rules editor
		VisibilityRulesEditor.Draw(state.VisibilityRules);

		ImGuiHelpers.ScaledDummy(5);

		ImGui.Unindent();
	}

	private void RenderPositioningSection(OverlayEditState state)
	{
		ImGui.Separator();
		ImGui.TextColored(UIConstants.SectionHeaderColor, "Positioning");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		// Mode dropdown
		ImGui.Text("Mode");
		ImGui.SetNextItemWidth(UIConstants.ComboWidth);
		if (ImGui.BeginCombo("##Mode", GetPositionModeDisplayName(state.PositionMode)))
		{
			foreach (var position in Enum.GetValues<ScreenPositionMode>())
			{
				if (ImGui.Selectable(GetPositionModeDisplayName(position), state.PositionMode == position))
				{
					state.PositionMode = position;
				}
			}
			ImGui.EndCombo();
		}
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("System: Positioned by Dalamud window system\nFullscreen: Cover entire screen");

		ImGuiHelpers.ScaledDummy(5);

		// Determine if controls should be disabled
		bool isSystem = state.PositionMode == ScreenPositionMode.System;
		bool isFullscreen = state.PositionMode == ScreenPositionMode.Fullscreen;
		bool disableControls = isSystem || isFullscreen;

		// The user moves system windows with the mouse, so show where the window is instead of the settings
		OverlayEditState shown = state;
		if (isSystem)
		{
			(Vector2 position, Vector2 size) = _overlayManager.GetBounds(state.Guid);
			shown = new OverlayEditState
			{
				PositionMode = ScreenPositionMode.System, PositionX = position.X, PositionY = position.Y, PositionWidth = size.X, PositionHeight = size.Y
			};
		}

		// Side-by-side layout: Position/Size controls on left, Preview on right
		float posAvailWidth = ImGui.GetContentRegionAvail().X;
		float controlsWidth = 260 * ImGuiHelpers.GlobalScale;
		float previewWidth = 200 * ImGuiHelpers.GlobalScale;
		bool useSideBySide = posAvailWidth > (controlsWidth + previewWidth + 20 * ImGuiHelpers.GlobalScale);

		if (useSideBySide)
		{
			ImGui.BeginGroup();
		}

		// Position and Size controls (always visible, disabled when System or Fullscreen)
		RenderPositionSizeControls(shown, disableControls);

		if (useSideBySide)
		{
			ImGui.EndGroup();
			ImGui.SameLine();
			ImGuiHelpers.ScaledDummy(10, 0);
			ImGui.SameLine();
		}

		// Draw position visualizer
		if (useSideBySide)
		{
			ImGui.BeginGroup();
		}
		else
		{
			ImGuiHelpers.ScaledDummy(10);
		}

		ImGui.Text("Preview");
		ImGuiHelpers.ScaledDummy(2);
		ScreenPositionMode? clickedPosition = PositionVisualizer.Draw(
			shown.PositionMode,
			shown.PositionX,
			shown.PositionY,
			shown.PositionWidth,
			shown.PositionHeight,
			previewWidth / ImGuiHelpers.GlobalScale);

		if (useSideBySide)
		{
			ImGui.EndGroup();
		}

		// Handle anchor click - update dropdown selection
		if (clickedPosition.HasValue)
		{
			state.PositionMode = clickedPosition.Value;
		}

		ImGuiHelpers.ScaledDummy(5);

		ImGui.Unindent();
	}

	private static void RenderPositionSizeControls(OverlayEditState state, bool disabled)
	{
		ImGui.Text("Position and Size");
		ImGuiHelpers.ScaledDummy(2);

		if (disabled)
			ImGui.BeginDisabled();

		float posLabelWidth = 80 * ImGuiHelpers.GlobalScale;
		float posInputWidth = 100 * ImGuiHelpers.GlobalScale;
		float posBtnWidth = 24 * ImGuiHelpers.GlobalScale;
		float stepSize = 1f;

		// X Offset
		ImGui.Text("X Offset:");
		ImGui.SameLine(posLabelWidth);
		ImGui.SetNextItemWidth(posInputWidth);
		ImGui.InputFloat("##PositionX", ref state.PositionX, 0f, 0f, "%.1f%%");
		state.PositionX = Math.Clamp(state.PositionX, -100f, 100f);
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Horizontal offset from anchor point (% of screen width)");
		ImGui.SameLine();
		if (ImGui.Button("-##PosX", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionX = Math.Max(-100f, state.PositionX - stepSize);
		}
		ImGui.SameLine();
		if (ImGui.Button("+##PosX", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionX = Math.Min(100f, state.PositionX + stepSize);
		}

		// Y Offset
		ImGui.Text("Y Offset:");
		ImGui.SameLine(posLabelWidth);
		ImGui.SetNextItemWidth(posInputWidth);
		ImGui.InputFloat("##PositionY", ref state.PositionY, 0f, 0f, "%.1f%%");
		state.PositionY = Math.Clamp(state.PositionY, -100f, 100f);
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Vertical offset from anchor point (% of screen height)");
		ImGui.SameLine();
		if (ImGui.Button("-##PosY", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionY = Math.Max(-100f, state.PositionY - stepSize);
		}
		ImGui.SameLine();
		if (ImGui.Button("+##PosY", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionY = Math.Min(100f, state.PositionY + stepSize);
		}

		// Width
		ImGui.Text("Width:");
		ImGui.SameLine(posLabelWidth);
		ImGui.SetNextItemWidth(posInputWidth);
		ImGui.InputFloat("##PositionWidth", ref state.PositionWidth, 0f, 0f, "%.1f%%");
		state.PositionWidth = Math.Clamp(state.PositionWidth, 1f, 100f);
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Overlay width (% of screen width)");
		ImGui.SameLine();
		if (ImGui.Button("-##PosW", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionWidth = Math.Max(1f, state.PositionWidth - stepSize);
		}
		ImGui.SameLine();
		if (ImGui.Button("+##PosW", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionWidth = Math.Min(100f, state.PositionWidth + stepSize);
		}

		// Height
		ImGui.Text("Height:");
		ImGui.SameLine(posLabelWidth);
		ImGui.SetNextItemWidth(posInputWidth);
		ImGui.InputFloat("##PositionHeight", ref state.PositionHeight, 0f, 0f, "%.1f%%");
		state.PositionHeight = Math.Clamp(state.PositionHeight, 1f, 100f);
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Overlay height (% of screen height)");
		ImGui.SameLine();
		if (ImGui.Button("-##PosH", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionHeight = Math.Max(1f, state.PositionHeight - stepSize);
		}
		ImGui.SameLine();
		if (ImGui.Button("+##PosH", new Vector2(posBtnWidth, 0)) || (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left)))
		{
			if (ShouldRepeatTrigger())
				state.PositionHeight = Math.Min(100f, state.PositionHeight + stepSize);
		}

		if (disabled)
			ImGui.EndDisabled();
	}

	private void RenderAdvancedSection(OverlayEditState state)
	{
		ImGui.Separator();
		ImGui.TextColored(UIConstants.SectionHeaderColor, "Advanced");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		// Use the saved URL, an unsaved one would be reverted by the next sync
		var config = _config.Overlays.Find(o => o.Guid == state.Guid);

		// Action buttons
		if (ImGui.Button("Reload", new Vector2(UIConstants.ButtonWidth, 0)))
		{
			if (config != null)
				_overlayManager.NavigateOverlay(config.Guid, config.Url);
		}
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Reload the overlay with its saved URL");

		ImGui.SameLine();

		if (ImGui.Button("Dev Tools", new Vector2(UIConstants.LargeButtonWidth, 0)))
		{
			_overlayManager.OpenDevTools(state.Guid);
		}
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Open browser developer tools");

		ImGui.SameLine();

		if (ImGui.Button("Open in Browser") && config != null)
		{
			OpenInBrowserRequested?.Invoke(config);
		}
		if (ImGui.IsItemHovered())
			ImGui.SetTooltip("Open the saved URL in the browser window, to log in or to change settings of the page.\nThe overlay uses the same logins and settings.");

		ImGuiHelpers.ScaledDummy(5);

		float labelWidth = 160 * ImGuiHelpers.GlobalScale;

		// Custom CSS
		bool hasCss = !string.IsNullOrWhiteSpace(state.CustomCss);
		ImGui.Text("Custom CSS:");
		ImGui.SameLine();
		ImGui.TextColored(hasCss ? UIConstants.EnabledIndicatorColor : UIConstants.DisabledIndicatorColor,
			hasCss ? "enabled" : "disabled");
		ImGui.SameLine(labelWidth);
		if (ImGui.Button("Edit##CustomCss", new Vector2(UIConstants.SmallButtonWidth, 0)))
		{
			OpenEditor($"Editing Custom CSS for {state.Name}", state.CustomCss, code => state.CustomCss = code);
		}

		// Custom JS
		bool hasJs = !string.IsNullOrWhiteSpace(state.CustomJs);
		ImGui.Text("Custom JS:");
		ImGui.SameLine();
		ImGui.TextColored(hasJs ? UIConstants.EnabledIndicatorColor : UIConstants.DisabledIndicatorColor,
			hasJs ? "enabled" : "disabled");
		ImGui.SameLine(labelWidth);
		if (ImGui.Button("Edit##CustomJs", new Vector2(UIConstants.SmallButtonWidth, 0)))
		{
			OpenEditor($"Editing Custom JS for {state.Name}", state.CustomJs, code => state.CustomJs = code);
		}

		ImGuiHelpers.ScaledDummy(5);

		ImGui.Unindent();
	}

	#endregion

	#region Helper Methods

	/// <summary>
	/// Checks if a repeat button should trigger.
	/// Initial click triggers immediately, then repeats after 0.5s hold with 0.1s interval.
	/// </summary>
	private static bool ShouldRepeatTrigger()
	{
		float holdDuration = ImGui.GetIO().MouseDownDuration[0];
		if (ImGui.IsItemActivated())
			return true;
		if (holdDuration > 0.5f)
		{
			// Trigger every 0.1 seconds (reduced from every frame)
			float repeatInterval = 0.1f;
			float timeSinceStart = holdDuration - 0.5f;
			float prevTime = timeSinceStart - ImGui.GetIO().DeltaTime;
			return (int)(timeSinceStart / repeatInterval) > (int)(prevTime / repeatInterval);
		}
		return false;
	}

	private static string GetPositionModeDisplayName(ScreenPositionMode positionMode)
	{
		return positionMode switch
		{
			ScreenPositionMode.System => "System",
			ScreenPositionMode.Fullscreen => "Fullscreen",
			ScreenPositionMode.TopLeft => "Top Left",
			ScreenPositionMode.Top => "Top",
			ScreenPositionMode.TopRight => "Top Right",
			ScreenPositionMode.CenterLeft => "Center Left",
			ScreenPositionMode.Center => "Center",
			ScreenPositionMode.CenterRight => "Center Right",
			ScreenPositionMode.BottomLeft => "Bottom Left",
			ScreenPositionMode.BottomCenter => "Bottom Center",
			ScreenPositionMode.BottomRight => "Bottom Right",
			_ => positionMode.ToString()
		};
	}

	private void OpenEditor(string title, string currentCode, Action<string> onSave)
	{
		var window = new TextEditorWindow(title, currentCode, onSave, () => { });
		_activeEditors.Add(window);
	}

	private void DrawActiveEditors()
	{
		for (int i = _activeEditors.Count - 1; i >= 0; i--)
		{
			var editor = _activeEditors[i];
			if (!editor.IsOpen)
			{
				_activeEditors.RemoveAt(i);
				continue;
			}

			bool open = true;
			editor.PreDraw();
			ImGui.SetNextWindowSize(editor.SizeConstraints!.Value.MinimumSize, ImGuiCond.FirstUseEver);
			if (ImGui.Begin(editor.WindowName, ref open, editor.Flags))
			{
				editor.Draw();
			}
			ImGui.End();

			// Close if X button was clicked (open became false) or editor closed itself
			if (!open)
				editor.IsOpen = false;
		}
	}

	#endregion

	#region Delete Confirmation

	private void RenderDeleteConfirmationPopup()
	{
		Vector2 center = ImGui.GetMainViewport().GetCenter();
		ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));

		if (ImGui.BeginPopupModal("Delete Overlay?", ImGuiWindowFlags.AlwaysAutoResize))
		{
			float padding = UIConstants.StandardPadding;
			float iconSize = 64 * ImGuiHelpers.GlobalScale;

			// Top padding
			ImGui.Dummy(new Vector2(0, padding / 2));

			ImGui.Dummy(new Vector2(padding, 0));
			ImGui.SameLine();

			// Icon on left side
			if (_texWarningIcon != null)
			{
				ImGui.Dummy(new Vector2(0, padding / 2));
				ImGui.Image(_texWarningIcon.GetWrapOrEmpty().Handle, new Vector2(iconSize, iconSize));
				ImGui.SameLine();
			}

			// Message on right side
			ImGui.BeginGroup();
			ImGuiHelpers.ScaledDummy(5);
			ImGui.Text($"Are you sure you want to delete the overlay \"{_pendingDeleteName}\"?");
			ImGui.Spacing();
			ImGui.TextColored(UIConstants.ModalSubtextColor, "This action cannot be undone.");
			ImGui.EndGroup();

			ImGui.SameLine();
			ImGui.Dummy(new Vector2(padding, 0));

			ImGui.Dummy(new Vector2(0, padding));
			ImGui.Separator();
			ImGui.Dummy(new Vector2(0, padding / 2));

			ImGui.Dummy(new Vector2(padding, 0));
			ImGui.SameLine();

			if (ImGui.Button("Delete", new Vector2(UIConstants.ButtonWidth, 0)))
			{
				if (_pendingDeleteGuid.HasValue)
				{
					_editStates.RemoveAll(s => s.Guid == _pendingDeleteGuid.Value);
				}
				_pendingDeleteGuid = null;
				_pendingDeleteName = null;
				ImGui.CloseCurrentPopup();
			}

			ImGui.SameLine();

			if (ImGui.Button("Cancel", new Vector2(UIConstants.ButtonWidth, 0)))
			{
				_pendingDeleteGuid = null;
				_pendingDeleteName = null;
				ImGui.CloseCurrentPopup();
			}

			ImGui.Dummy(new Vector2(0, padding / 2));

			ImGui.EndPopup();
		}
	}

	#endregion
}
