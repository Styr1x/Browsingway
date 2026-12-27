namespace Browsingway.SamplePlugin.Examples;

internal interface IExample
{
	string Name { get; }
	string Description { get; }

	/// <summary>Draws the tab in the window of the sample.</summary>
	void Draw();

	/// <summary>Called in every frame, even if the window is closed.</summary>
	void DrawOutside()
	{
	}
}