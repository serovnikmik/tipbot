using System;
using System.Reflection;

namespace TipBot
{
    public static class TipBotVersion
    {
        public static string Current
        {
            get
            {
                try
                {
                    Assembly assembly = typeof(TipBotVersion).Assembly;
                    object[] attributes = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                    if (attributes.Length > 0)
                    {
                        string informational = ((AssemblyInformationalVersionAttribute)attributes[0]).InformationalVersion;
                        if (!string.IsNullOrWhiteSpace(informational)) return informational.Trim();
                    }

                    Version version = assembly.GetName().Version;
                    if (version != null)
                    {
                        return new Version(Math.Max(0, version.Major), Math.Max(0, version.Minor),
                            Math.Max(0, version.Build)).ToString(3);
                    }
                }
                catch
                {
                    // Version reporting must never prevent the bot from starting.
                }
                return "0.0.0";
            }
        }
    }
}
