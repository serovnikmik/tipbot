using System;

namespace TipBotUpdater
{
    internal sealed class UpdateException : Exception
    {
        public UpdateException(string message) : base(message) { }
        public UpdateException(string message, Exception inner) : base(message, inner) { }
    }

    internal static class UpdatePaths
    {
        internal const string HostRoot = @"C:\Streamer.bot";
        internal const string HostExe = HostRoot + @"\Streamer.bot.exe";
        internal const string DataRoot = HostRoot + @"\data";
        internal const string TipBotRoot = HostRoot + @"\TipBot";
        internal const string UpdatesRoot = HostRoot + @"\TipBot-updates";
        internal const string AvatarRelativePath = @"assets\rakiyana_avatar_icon.png";
        internal const string PowerShellExe = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
        internal const int HostStopTimeoutMilliseconds = 90000;
        internal const int UpdateScriptTimeoutMilliseconds = 600000;
        internal const int HealthTimeoutMilliseconds = 120000;

        internal static string LiveAvatar
        {
            get { return System.IO.Path.Combine(TipBotRoot, AvatarRelativePath); }
        }
    }
}
