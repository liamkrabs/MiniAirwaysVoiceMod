using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MiniAirwaysVoiceMod.Core
{
    internal sealed class MacKeychain
    {
        private const string Security = "/System/Library/Frameworks/Security.framework/Security";
        private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const int NotFound = -25300, Duplicate = -25299;
        private readonly byte[] service;
        private static readonly byte[] Account = Encoding.UTF8.GetBytes("voice-profile");

        internal MacKeychain(string name) { service = Encoding.UTF8.GetBytes(name); }

        [DllImport(Security)] private static extern int SecKeychainFindGenericPassword(IntPtr search, uint slen, byte[] svc, uint alen, byte[] acct, out uint length, out IntPtr data, out IntPtr item);
        [DllImport(Security)] private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint slen, byte[] svc, uint alen, byte[] acct, uint length, byte[] data, IntPtr item);
        [DllImport(Security)] private static extern int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, uint length, byte[] data);
        [DllImport(Security)] private static extern int SecKeychainItemDelete(IntPtr item);
        [DllImport(Security)] private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);
        [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr obj);

        private static void Check(int status)
        {
            if (status != 0) throw new IOException($"macOS 钥匙串不可用 / Keychain error ({status})");
        }

        private byte[] WithItem(Func<IntPtr, IntPtr, int, byte[]> action)
        {
            int status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)service.Length, service, (uint)Account.Length, Account,
                out uint length, out IntPtr data, out IntPtr item);
            if (status == NotFound) return null;
            Check(status);
            try { return action(item, data, checked((int)length)); }
            finally
            {
                if (data != IntPtr.Zero) SecKeychainItemFreeContent(IntPtr.Zero, data);
                if (item != IntPtr.Zero) CFRelease(item);
            }
        }

        internal byte[] Read() => WithItem((item, data, length) =>
        {
            var copy = new byte[length];
            if (length > 0) Marshal.Copy(data, copy, 0, length);
            return copy;
        });

        internal void Write(byte[] data)
        {
            int status = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)service.Length, service,
                (uint)Account.Length, Account, (uint)data.Length, data, IntPtr.Zero);
            if (status != Duplicate) { Check(status); return; }
            if (WithItem((item, _, __) =>
            {
                Check(SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)data.Length, data));
                return Array.Empty<byte>();
            }) == null) throw new IOException("钥匙串项目已改变，请重新保存");
        }

        internal void Delete() => WithItem((item, _, __) =>
        {
            Check(SecKeychainItemDelete(item));
            return Array.Empty<byte>();
        });
    }
}
