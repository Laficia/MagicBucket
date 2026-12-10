using System;

namespace SrankFlag;

internal sealed class MainActions
{
	internal Action<string> Search = (string _) =>
	{
	};

	internal Action NextDc = () =>
	{
	};

	internal Action ToggleOnlyOpen = () =>
	{
	};

	internal Action Refresh = () =>
	{
	};

	internal Action OpenAuto = () =>
	{
	};

	internal Action Legacy = () =>
	{
	};

	internal Action Mini = () =>
	{
	};

	internal Action StopAll = () =>
	{
	};

	internal Action AllWorlds = () =>
	{
	};

	internal Action ClearWorlds = () =>
	{
	};

	internal Action CurrentWorldOnly = () =>
	{
	};

	internal Action<string> ToggleWorld = (string _) =>
	{
	};

	internal Action<string> TogglePatch = (string _) =>
	{
	};

	internal Action<string> SelectDc = (string _) =>
	{
	};

	internal Action<string> SelectPatch = (string _) =>
	{
	};

	internal Action OpenSettings = () =>
	{
	};

	internal Action OpenHistory = () =>
	{
	};
	internal Action OpenConditions = () => { };
	internal Action OpenWatch = () => { };
	internal Action OpenHidden = () => { };
	internal Action OpenSpawnAssist = () => { };
	internal Action OpenClassic = () => { };
	internal Action<string> SelectRow = _ => { };
	internal Action<string, string> ViewPointMap = (_, _) => { };
	internal Action<string> ToggleHuntFilter = _ => { };
	internal Action<string, string> ToggleWatch = (_, _) => { };

	internal Action<string, string> Primary = (string _, string _) =>
	{
	};

	internal Action<string, string, uint, float, float> FlagPoint = (string _, string _, uint _, float _, float _) =>
	{
	};

	internal Action<string, string> GotoAetheryte = (string _, string _) =>
	{
	};

	internal Action<string, string> FlagAetheryte = (string _, string _) =>
	{
	};

	internal Action<string> Expand = (string _) =>
	{
	};

	internal Action<string, string> SelectHuntWorld = (string _, string _) =>
	{
	};

	internal Action Closed = () =>
	{
	};
}
