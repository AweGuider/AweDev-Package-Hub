using System.Collections.Generic;

using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubSemanticDiffView : VisualElement
	{
		private static readonly Font DiffFont = EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font;

		private readonly VisualElement _lines;
		private readonly ScrollView _scroll;

		public PackageHubSemanticDiffView()
		{
			AddToClassList("package-hub-semantic-diff");
			_scroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal)
			{
				nestedInteractionKind = ScrollView.NestedInteractionKind.ForwardScrolling
			};
			_scroll.AddToClassList("package-hub-semantic-diff-scroll");
			_scroll.RegisterCallback<WheelEvent>(HandleWheel, TrickleDown.TrickleDown);
			_lines = new VisualElement();
			_lines.AddToClassList("package-hub-semantic-diff-lines");
			_scroll.Add(_lines);
			Add(_scroll);
		}

		private void HandleWheel(WheelEvent wheelEvent)
		{
			Scroller scroller = wheelEvent.shiftKey
				? _scroll.horizontalScroller
				: _scroll.verticalScroller;
			float delta = wheelEvent.delta.y * _scroll.mouseWheelScrollSize;
			float nextValue = Mathf.Clamp(scroller.value + delta, scroller.lowValue, scroller.highValue);
			if (Mathf.Approximately(scroller.value, nextValue))
			{
				return;
			}

			scroller.value = nextValue;
			wheelEvent.PreventDefault();
			wheelEvent.StopPropagation();
		}

		public void SetContent(string content)
		{
			_lines.Clear();
			IReadOnlyList<PackageHubDiffLine> diffLines = PackageHubUnifiedDiff.Parse(content);
			if (diffLines.Count == 0)
			{
				AddMessage("No text comparison is available for this file.");
				return;
			}

			foreach (PackageHubDiffLine diffLine in diffLines)
			{
				if (diffLine.Kind == PackageHubDiffLineKind.Metadata)
				{
					continue;
				}

				VisualElement row = new VisualElement();
				row.AddToClassList("package-hub-semantic-diff-line");
				row.AddToClassList(GetLineClass(diffLine.Kind));

				Label oldLineNumber = new Label(FormatLineNumber(diffLine.OldLineNumber));
				oldLineNumber.AddToClassList("package-hub-semantic-diff-number");
				Label newLineNumber = new Label(FormatLineNumber(diffLine.NewLineNumber));
				newLineNumber.AddToClassList("package-hub-semantic-diff-number");
				Label marker = new Label(diffLine.Marker);
				marker.AddToClassList("package-hub-semantic-diff-marker");
				Label text = new Label(diffLine.Text)
				{
					enableRichText = false
				};
				text.AddToClassList("package-hub-semantic-diff-code");
				ApplyDiffFont(oldLineNumber, newLineNumber, marker, text);

				row.Add(oldLineNumber);
				row.Add(newLineNumber);
				row.Add(marker);
				row.Add(text);
				_lines.Add(row);
			}
		}

		private static void ApplyDiffFont(params Label[] labels)
		{
			if (DiffFont == null)
			{
				return;
			}

			foreach (Label label in labels)
			{
				label.style.unityFont = DiffFont;
			}
		}

		private void AddMessage(string message)
		{
			Label label = new Label(message);
			label.AddToClassList("package-hub-semantic-diff-message");
			_lines.Add(label);
		}

		private static string FormatLineNumber(int? lineNumber)
		{
			return lineNumber?.ToString() ?? string.Empty;
		}

		private static string GetLineClass(PackageHubDiffLineKind kind)
		{
			switch (kind)
			{
				case PackageHubDiffLineKind.Added:
					return "package-hub-semantic-diff-line--added";
				case PackageHubDiffLineKind.Removed:
					return "package-hub-semantic-diff-line--removed";
				case PackageHubDiffLineKind.Hunk:
					return "package-hub-semantic-diff-line--hunk";
				case PackageHubDiffLineKind.Message:
					return "package-hub-semantic-diff-line--message";
				default:
					return "package-hub-semantic-diff-line--context";
			}
		}
	}
}
