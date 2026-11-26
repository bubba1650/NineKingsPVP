using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using Steamworks;

namespace _9_Kings_Mod.Networking
{
    /// <summary>
    /// Thin P/Invoke wrapper over 9 Kings' already-loaded steam_api64.dll.
    /// Needed because Unity IL2CPP stripped SteamMatchmaking, SteamNetworking,
    /// and SteamUser from com.rlabrecque.steamworks.net.dll, even though the
    /// native interface pointers are still initialized in CSteamAPIContext.
    /// </summary>
    public static class SteamNative
    {
        private const string SteamDll = "steam_api64";

        // ---- Steamworks Constants (Windows x64 ABI, Pack = 8) ----
        public const int k_iCallback_GameLobbyJoinRequested = 333;
        public const int k_iCallback_LobbyEnter = 504;
        public const int k_iCallback_LobbyDataUpdate = 505;
        public const int k_iCallback_LobbyChatUpdate = 506;
        public const int k_iCallback_LobbyCreated = 513;
        public const int k_iCallback_SteamAPICallCompleted = 703;
        public const int k_iCallback_P2PSessionRequest = 1202;
        public const int k_iCallback_P2PSessionConnectFail = 1203;

        public const int k_ELobbyTypePrivate = 0;
        public const int k_ELobbyTypeFriendsOnly = 1;
        public const int k_ELobbyTypePublic = 2;

        public const uint k_EChatRoomEnterResponseSuccess = 1;

        public const uint k_EChatMemberStateChangeEntered = 0x0001;
        public const uint k_EChatMemberStateChangeLeft = 0x0002;
        public const uint k_EChatMemberStateChangeDisconnected = 0x0004;
        public const uint k_EChatMemberStateChangeKicked = 0x0008;
        public const uint k_EChatMemberStateChangeBanned = 0x0010;

        public const int k_EP2PSendUnreliable = 0;
        public const int k_EP2PSendUnreliableNoDelay = 1;
        public const int k_EP2PSendReliable = 2;
        public const int k_EP2PSendReliableWithBuffering = 3;

        public const int k_EFriendFlagImmediate = 0x04;

        // ---- Native Structs (Windows x64 Pack = 8) ----

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct NativeCallbackMsg_t
        {
            public int m_hSteamUser;
            public int m_iCallback;
            public IntPtr m_pubParam;
            public int m_cubParam;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct NativeSteamAPICallCompleted_t
        {
            public ulong m_hAsyncCall;
            public int m_iCallback;
            public uint m_cubParam;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct GameLobbyJoinRequested_t
        {
            public ulong m_steamIDLobby;
            public ulong m_steamIDFriend;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct LobbyCreated_t
        {
            public int m_eResult; // EResult (1 == k_EResultOK)
            public ulong m_ulSteamIDLobby;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct LobbyEnter_t
        {
            public ulong m_ulSteamIDLobby;
            public uint m_rgfChatPermissions;
            [MarshalAs(UnmanagedType.I1)]
            public bool m_bLocked;
            public uint m_EChatRoomEnterResponse;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct LobbyDataUpdate_t
        {
            public ulong m_ulSteamIDLobby;
            public ulong m_ulSteamIDMember;
            public byte m_bSuccess;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct LobbyChatUpdate_t
        {
            public ulong m_ulSteamIDLobby;
            public ulong m_ulSteamIDUserChanged;
            public ulong m_ulSteamIDMakingChange;
            public uint m_rgfChatMemberStateChange;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct P2PSessionRequest_t
        {
            public ulong m_steamIDRemote;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct P2PSessionConnectFail_t
        {
            public ulong m_steamIDRemote;
            public byte m_eP2PSessionError;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct FriendGameInfo_t
        {
            public ulong m_gameID;
            public uint m_unGameIP;
            public ushort m_usGamePort;
            public ushort m_usQueryPort;
            public ulong m_steamIDLobby;
        }

        // ---- Raw DLL Imports (Verified against 9 Kings' steam_api64.dll) ----

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_SteamUser_v023();

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_SteamFriends_v017();

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_SteamMatchmaking_v009();

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_SteamNetworking_v006();

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern int SteamAPI_GetHSteamPipe();

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern void SteamAPI_ManualDispatch_RunFrame(int hSteamPipe);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ManualDispatch_GetNextCallback(int hSteamPipe, IntPtr pCallbackMsg);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern void SteamAPI_ManualDispatch_FreeLastCallback(int hSteamPipe);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ManualDispatch_GetAPICallResult(
            int hSteamPipe,
            ulong hSteamAPICall,
            IntPtr pCallback,
            int cubCallback,
            int iCallbackExpected,
            [MarshalAs(UnmanagedType.I1)] out bool pbFailed);

        // ISteamUser
        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong SteamAPI_ISteamUser_GetSteamID(IntPtr self);

        // ISteamFriends
        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_ISteamFriends_GetPersonaName(IntPtr self);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_ISteamFriends_GetFriendPersonaName(IntPtr self, ulong steamIDFriend);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern int SteamAPI_ISteamFriends_GetFriendCount(IntPtr self, int iFriendFlags);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong SteamAPI_ISteamFriends_GetFriendByIndex(IntPtr self, int iFriend, int iFriendFlags);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamFriends_GetFriendGamePlayed(IntPtr self, ulong steamIDFriend, out FriendGameInfo_t pFriendGameInfo);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern void SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(IntPtr self, ulong steamIDLobby);

        // ISteamMatchmaking
        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong SteamAPI_ISteamMatchmaking_CreateLobby(IntPtr self, int eLobbyType, int cMaxMembers);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong SteamAPI_ISteamMatchmaking_JoinLobby(IntPtr self, ulong steamIDLobby);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern void SteamAPI_ISteamMatchmaking_LeaveLobby(IntPtr self, ulong steamIDLobby);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamMatchmaking_InviteUserToLobby(IntPtr self, ulong steamIDLobby, ulong steamIDInvitee);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern int SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(IntPtr self, ulong steamIDLobby);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(IntPtr self, ulong steamIDLobby, int iMember);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyOwner(IntPtr self, ulong steamIDLobby);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamMatchmaking_SetLobbyData(
            IntPtr self,
            ulong steamIDLobby,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string pchKey,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string pchValue);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_ISteamMatchmaking_GetLobbyData(
            IntPtr self,
            ulong steamIDLobby,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string pchKey);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamMatchmaking_SetLobbyJoinable(
            IntPtr self,
            ulong steamIDLobby,
            [MarshalAs(UnmanagedType.I1)] bool bLobbyJoinable);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamMatchmaking_RequestLobbyData(IntPtr self, ulong steamIDLobby);

        // ISteamNetworking (Legacy P2P — clean ABI, reliable up to 1MB, automatic NAT/relay)
        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworking_SendP2PPacket(
            IntPtr self,
            ulong steamIDRemote,
            byte[] pubData,
            uint cubData,
            int eP2PSendType,
            int nChannel);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworking_IsP2PPacketAvailable(
            IntPtr self,
            out uint pcubMsgSize,
            int nChannel);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworking_ReadP2PPacket(
            IntPtr self,
            byte[] pubDest,
            uint cubDest,
            out uint pcubMsgSize,
            out ulong psteamIDRemote,
            int nChannel);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(IntPtr self, ulong steamIDRemote);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworking_CloseP2PSessionWithUser(IntPtr self, ulong steamIDRemote);

        [DllImport(SteamDll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamNetworking_AllowP2PPacketRelay(
            IntPtr self,
            [MarshalAs(UnmanagedType.I1)] bool bAllow);

        // ---- Interface Pointer Helpers ----

        public static bool IsSteamReady =>
            GetSteamUserPtr() != IntPtr.Zero &&
            GetSteamMatchmakingPtr() != IntPtr.Zero &&
            GetSteamNetworkingPtr() != IntPtr.Zero;

        private static IntPtr GetSteamUserPtr()
        {
            var ptr = CSteamAPIContext.m_pSteamUser;
            return ptr != IntPtr.Zero ? ptr : SteamAPI_SteamUser_v023();
        }

        private static IntPtr GetSteamFriendsPtr()
        {
            var ptr = CSteamAPIContext.m_pSteamFriends;
            return ptr != IntPtr.Zero ? ptr : SteamAPI_SteamFriends_v017();
        }

        private static IntPtr GetSteamMatchmakingPtr()
        {
            var ptr = CSteamAPIContext.m_pSteamMatchmaking;
            return ptr != IntPtr.Zero ? ptr : SteamAPI_SteamMatchmaking_v009();
        }

        private static IntPtr GetSteamNetworkingPtr()
        {
            var ptr = CSteamAPIContext.m_pSteamNetworking;
            return ptr != IntPtr.Zero ? ptr : SteamAPI_SteamNetworking_v006();
        }

        private static string PtrToUtf8String(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return string.Empty;
            return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
        }

        // ---- Clean Public API ----

        public static ulong GetLocalSteamId()
        {
            var ptr = GetSteamUserPtr();
            return ptr == IntPtr.Zero ? 0UL : SteamAPI_ISteamUser_GetSteamID(ptr);
        }

        public static string GetLocalPersonaName()
        {
            var ptr = GetSteamFriendsPtr();
            return ptr == IntPtr.Zero ? "Unknown" : PtrToUtf8String(SteamAPI_ISteamFriends_GetPersonaName(ptr));
        }

        public static string GetFriendPersonaName(ulong steamId)
        {
            var ptr = GetSteamFriendsPtr();
            if (ptr == IntPtr.Zero || steamId == 0) return "Unknown";
            return PtrToUtf8String(SteamAPI_ISteamFriends_GetFriendPersonaName(ptr, steamId));
        }

        public static int GetFriendCount(int flags = k_EFriendFlagImmediate)
        {
            var ptr = GetSteamFriendsPtr();
            return ptr == IntPtr.Zero ? 0 : SteamAPI_ISteamFriends_GetFriendCount(ptr, flags);
        }

        public static ulong GetFriendByIndex(int index, int flags = k_EFriendFlagImmediate)
        {
            var ptr = GetSteamFriendsPtr();
            return ptr == IntPtr.Zero ? 0UL : SteamAPI_ISteamFriends_GetFriendByIndex(ptr, index, flags);
        }

        public static bool GetFriendGamePlayed(ulong friendSteamId, out FriendGameInfo_t info)
        {
            var ptr = GetSteamFriendsPtr();
            if (ptr == IntPtr.Zero)
            {
                info = default;
                return false;
            }
            return SteamAPI_ISteamFriends_GetFriendGamePlayed(ptr, friendSteamId, out info);
        }

        public static void OpenInviteOverlay(ulong lobbyId)
        {
            var ptr = GetSteamFriendsPtr();
            if (ptr != IntPtr.Zero && lobbyId != 0)
                SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(ptr, lobbyId);
        }

        public static ulong CreateLobby(int lobbyType, int maxMembers)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr == IntPtr.Zero ? 0UL : SteamAPI_ISteamMatchmaking_CreateLobby(ptr, lobbyType, maxMembers);
        }

        public static ulong JoinLobby(ulong lobbyId)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr == IntPtr.Zero ? 0UL : SteamAPI_ISteamMatchmaking_JoinLobby(ptr, lobbyId);
        }

        public static void LeaveLobby(ulong lobbyId)
        {
            var ptr = GetSteamMatchmakingPtr();
            if (ptr != IntPtr.Zero && lobbyId != 0)
                SteamAPI_ISteamMatchmaking_LeaveLobby(ptr, lobbyId);
        }

        public static bool InviteUserToLobby(ulong lobbyId, ulong inviteeSteamId)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr != IntPtr.Zero && SteamAPI_ISteamMatchmaking_InviteUserToLobby(ptr, lobbyId, inviteeSteamId);
        }

        public static int GetNumLobbyMembers(ulong lobbyId)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr == IntPtr.Zero || lobbyId == 0 ? 0 : SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(ptr, lobbyId);
        }

        public static ulong GetLobbyMemberByIndex(ulong lobbyId, int index)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr == IntPtr.Zero || lobbyId == 0 ? 0UL : SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(ptr, lobbyId, index);
        }

        public static ulong GetLobbyOwner(ulong lobbyId)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr == IntPtr.Zero || lobbyId == 0 ? 0UL : SteamAPI_ISteamMatchmaking_GetLobbyOwner(ptr, lobbyId);
        }

        public static bool SetLobbyData(ulong lobbyId, string key, string value)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr != IntPtr.Zero && lobbyId != 0 && SteamAPI_ISteamMatchmaking_SetLobbyData(ptr, lobbyId, key, value);
        }

        public static string GetLobbyData(ulong lobbyId, string key)
        {
            var ptr = GetSteamMatchmakingPtr();
            if (ptr == IntPtr.Zero || lobbyId == 0) return string.Empty;
            return PtrToUtf8String(SteamAPI_ISteamMatchmaking_GetLobbyData(ptr, lobbyId, key));
        }

        public static bool SetLobbyJoinable(ulong lobbyId, bool joinable)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr != IntPtr.Zero && lobbyId != 0 && SteamAPI_ISteamMatchmaking_SetLobbyJoinable(ptr, lobbyId, joinable);
        }

        public static bool RequestLobbyData(ulong lobbyId)
        {
            var ptr = GetSteamMatchmakingPtr();
            return ptr != IntPtr.Zero && lobbyId != 0 && SteamAPI_ISteamMatchmaking_RequestLobbyData(ptr, lobbyId);
        }

        public static bool SendP2PPacket(ulong remoteSteamId, byte[] data, int length, int sendType = k_EP2PSendReliable, int channel = 0)
        {
            var ptr = GetSteamNetworkingPtr();
            if (ptr == IntPtr.Zero || remoteSteamId == 0 || data == null || length <= 0) return false;
            return SteamAPI_ISteamNetworking_SendP2PPacket(ptr, remoteSteamId, data, (uint)length, sendType, channel);
        }

        public static bool IsP2PPacketAvailable(out uint msgSize, int channel = 0)
        {
            var ptr = GetSteamNetworkingPtr();
            if (ptr == IntPtr.Zero)
            {
                msgSize = 0;
                return false;
            }
            return SteamAPI_ISteamNetworking_IsP2PPacketAvailable(ptr, out msgSize, channel);
        }

        public static bool ReadP2PPacket(byte[] dest, out uint bytesRead, out ulong remoteSteamId, int channel = 0)
        {
            var ptr = GetSteamNetworkingPtr();
            if (ptr == IntPtr.Zero || dest == null)
            {
                bytesRead = 0;
                remoteSteamId = 0;
                return false;
            }
            return SteamAPI_ISteamNetworking_ReadP2PPacket(ptr, dest, (uint)dest.Length, out bytesRead, out remoteSteamId, channel);
        }

        public static bool AcceptP2PSessionWithUser(ulong remoteSteamId)
        {
            var ptr = GetSteamNetworkingPtr();
            return ptr != IntPtr.Zero && remoteSteamId != 0 && SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(ptr, remoteSteamId);
        }

        public static bool CloseP2PSessionWithUser(ulong remoteSteamId)
        {
            var ptr = GetSteamNetworkingPtr();
            return ptr != IntPtr.Zero && remoteSteamId != 0 && SteamAPI_ISteamNetworking_CloseP2PSessionWithUser(ptr, remoteSteamId);
        }

        public static bool AllowP2PPacketRelay(bool allow)
        {
            var ptr = GetSteamNetworkingPtr();
            return ptr != IntPtr.Zero && SteamAPI_ISteamNetworking_AllowP2PPacketRelay(ptr, allow);
        }

        // ---- Callback & CallResult Dispatch Bridge ----

        private static readonly Dictionary<int, List<Action<IntPtr>>> s_Callbacks = new();
        private static readonly Dictionary<ulong, (int ExpectedCallbackId, int StructSize, Action<IntPtr, bool> Handler)> s_CallResults = new();
        private static IntPtr s_NativeMsgBuffer = IntPtr.Zero;

        public static void RegisterCallback<T>(int callbackId, Action<T> handler) where T : struct
        {
            if (!s_Callbacks.TryGetValue(callbackId, out var list))
            {
                list = new List<Action<IntPtr>>();
                s_Callbacks[callbackId] = list;
            }
            list.Add(ptr =>
            {
                var data = Marshal.PtrToStructure<T>(ptr);
                handler(data);
            });
        }

        public static void RegisterCallResult<T>(ulong apiCallHandle, int expectedCallbackId, Action<T, bool> handler) where T : struct
        {
            if (apiCallHandle == 0)
            {
                handler(default, true);
                return;
            }

            s_CallResults[apiCallHandle] = (
                expectedCallbackId,
                Marshal.SizeOf<T>(),
                (ptr, failed) =>
                {
                    var data = (!failed && ptr != IntPtr.Zero) ? Marshal.PtrToStructure<T>(ptr) : default;
                    handler(data, failed);
                });
        }

        /// <summary>
        /// Replaces client-side Steamworks.CallbackDispatcher.RunFrame(false) so we can
        /// intercept Steam callbacks and CallResults while transparently forwarding all
        /// callbacks to 9 Kings' existing registered callbacks/callresults.
        /// </summary>
        internal static void RunClientCallbackFrame()
        {
            int hSteamPipe = SteamAPI_GetHSteamPipe();
            if (hSteamPipe == 0) return;

            if (s_NativeMsgBuffer == IntPtr.Zero)
            {
                s_NativeMsgBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<NativeCallbackMsg_t>());
            }

            SteamAPI_ManualDispatch_RunFrame(hSteamPipe);

            while (SteamAPI_ManualDispatch_GetNextCallback(hSteamPipe, s_NativeMsgBuffer))
            {
                try
                {
                    var msg = Marshal.PtrToStructure<NativeCallbackMsg_t>(s_NativeMsgBuffer);

                    if (msg.m_iCallback == k_iCallback_SteamAPICallCompleted)
                    {
                        var callCompleted = Marshal.PtrToStructure<NativeSteamAPICallCompleted_t>(msg.m_pubParam);
                        DispatchCallResult(hSteamPipe, callCompleted);
                    }
                    else
                    {
                        DispatchCallback(msg);
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[SteamNative] Error dispatching Steam callback: {ex}");
                }
                finally
                {
                    SteamAPI_ManualDispatch_FreeLastCallback(hSteamPipe);
                }
            }
        }

        private static void DispatchCallback(NativeCallbackMsg_t msg)
        {
            // 1. Dispatch to our mod's listeners
            if (s_Callbacks.TryGetValue(msg.m_iCallback, out var modHandlers))
            {
                for (int i = 0; i < modHandlers.Count; i++)
                {
                    try { modHandlers[i](msg.m_pubParam); }
                    catch (Exception ex) { Plugin.Log?.LogError($"[SteamNative] Mod callback {msg.m_iCallback} failed: {ex}"); }
                }
            }

            // 2. Forward to 9 Kings' own Steamworks.NET registered callbacks (e.g. GamepadTextInputDismissed_t)
            var gameCallbacks = CallbackDispatcher.m_registeredCallbacks;
            if (gameCallbacks != null && gameCallbacks.TryGetValue(msg.m_iCallback, out var gameList) && gameList != null)
            {
                for (int i = 0; i < gameList.Count; i++)
                {
                    try { gameList[i]?.OnRunCallback(msg.m_pubParam); }
                    catch (Exception ex) { Plugin.Log?.LogError($"[SteamNative] Game callback {msg.m_iCallback} failed: {ex}"); }
                }
            }
        }

        private static void DispatchCallResult(int hSteamPipe, NativeSteamAPICallCompleted_t completed)
        {
            // 1. Check if this CallResult belongs to our mod
            if (s_CallResults.TryGetValue(completed.m_hAsyncCall, out var entry))
            {
                s_CallResults.Remove(completed.m_hAsyncCall);
                int bufSize = Math.Max(entry.StructSize, (int)completed.m_cubParam);
                IntPtr tmp = Marshal.AllocHGlobal(bufSize);
                try
                {
                    bool ok = SteamAPI_ManualDispatch_GetAPICallResult(
                        hSteamPipe,
                        completed.m_hAsyncCall,
                        tmp,
                        bufSize,
                        completed.m_iCallback,
                        out bool failed);

                    entry.Handler(ok ? tmp : IntPtr.Zero, !ok || failed);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[SteamNative] Mod CallResult {completed.m_iCallback} failed: {ex}");
                }
                finally
                {
                    Marshal.FreeHGlobal(tmp);
                }
                return;
            }

            // 2. Forward to 9 Kings' own CallResults
            var gameCallResults = CallbackDispatcher.m_registeredCallResults;
            if (gameCallResults != null && gameCallResults.TryGetValue(completed.m_hAsyncCall, out var gameList) && gameList != null)
            {
                IntPtr tmp = Marshal.AllocHGlobal((int)completed.m_cubParam);
                try
                {
                    bool ok = SteamAPI_ManualDispatch_GetAPICallResult(
                        hSteamPipe,
                        completed.m_hAsyncCall,
                        tmp,
                        (int)completed.m_cubParam,
                        completed.m_iCallback,
                        out bool failed);

                    if (ok)
                    {
                        for (int i = 0; i < gameList.Count; i++)
                        {
                            try { gameList[i]?.OnRunCallResult(tmp, failed, completed.m_hAsyncCall); }
                            catch (Exception ex) { Plugin.Log?.LogError($"[SteamNative] Game CallResult {completed.m_iCallback} failed: {ex}"); }
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(tmp);
                }
            }
        }
    }

    /// <summary>
    /// Harmony hook into Steamworks.CallbackDispatcher.RunFrame so our P/Invoke
    /// callbacks share 9 Kings' single ManualDispatch loop cleanly.
    /// </summary>
    [HarmonyPatch(typeof(CallbackDispatcher), nameof(CallbackDispatcher.RunFrame))]
    internal static class SteamCallbackDispatcherPatch
    {
        private static bool Prefix(bool isGameServer)
        {
            if (isGameServer)
                return true; // Let game-server frames pass through untouched

            SteamNative.RunClientCallbackFrame();
            return false; // We already pumped ManualDispatch & forwarded game callbacks
        }
    }
}

