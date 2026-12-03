namespace CollationModifier.Services
{
    internal static class ClipboardHelper
    {
        public static bool TrySetText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

#if NETFRAMEWORK || WINDOWS
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch
            {
                return false;
            }
#else
            return false;
#endif
        }
    }
}
