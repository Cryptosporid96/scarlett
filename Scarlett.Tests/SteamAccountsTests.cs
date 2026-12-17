using Scarlett.Services.Library;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SteamAccountsTests
    {
        // Two accounts as Steam writes them, the second signed in last; the first not saved with Remember me.
        private const string Alice = "76561198000000001", Bob = "76561198000000002";
        private const string LoginUsers = """
            "users"
            {
            	"76561198000000001"
            	{
            		"AccountName"		"alice_main"
            		"PersonaName"		"Alice \"Ace\""
            		"RememberPassword"		"0"
            		"WantsOfflineMode"		"0"
            		"SkipOfflineModeWarning"		"0"
            		"AllowAutoLogin"		"0"
            		"MostRecent"		"0"
            		"Timestamp"		"1765000000"
            	}
            	"76561198000000002"
            	{
            		"AccountName"		"bob_alt"
            		"PersonaName"		"Bob"
            		"RememberPassword"		"1"
            		"WantsOfflineMode"		"0"
            		"SkipOfflineModeWarning"		"0"
            		"AllowAutoLogin"		"1"
            		"MostRecent"		"1"
            		"Timestamp"		"1765900000"
            	}
            }
            """;

        private sealed class FakeRegistry : ISteamRegistry
        {
            public string? AutoLoginUser { get; set; }
            public int RememberPassword { get; set; }
            public uint ActiveUser { get; set; }
            public void ForgetActiveUser() => ActiveUser = 0;
        }

        [Fact]
        public void Reads_every_account_with_its_names_and_remember_me()
        {
            var accounts = SteamAccounts.Parse(LoginUsers);
            Assert.Equal(new[] { Alice, Bob }, accounts.Select(a => a.SteamId));
            Assert.Equal("Alice \"Ace\"", accounts[0].Shown);
            Assert.Equal("alice_main", accounts[0].AccountName);
            Assert.False(accounts[0].Remembered);
            Assert.True(accounts[1].Remembered);
            Assert.True(accounts[1].MostRecent);
            Assert.Equal(39734274u, accounts[1].AccountId); // 76561198000000002 - 76561197960265728
        }

        [Fact]
        public void An_entry_without_a_sign_in_name_or_with_a_bad_id_is_left_out()
        {
            const string text = """
                "users"
                {
                	"76561198000000003" { "PersonaName" "Nameless" }
                	"12345" { "AccountName" "short_id" }
                	"76561198000000004" { "AccountName" "carol" }
                }
                """;
            Assert.Equal(new[] { "carol" }, SteamAccounts.Parse(text).Select(a => a.AccountName));
        }

        [Fact]
        public void No_file_content_means_no_accounts()
        {
            Assert.Empty(SteamAccounts.Parse(""));
            Assert.Empty(SteamAccounts.Parse("\"other\" { }"));
        }

        [Fact]
        public void Signing_in_as_one_marks_it_most_recent_and_the_others_not()
        {
            var after = SteamAccounts.SignInAs(LoginUsers, Alice)!;
            var accounts = SteamAccounts.Parse(after);
            Assert.True(accounts.Single(a => a.SteamId == Alice).MostRecent);
            Assert.False(accounts.Single(a => a.SteamId == Bob).MostRecent);
            Assert.Contains("\"AutoLogin\"\t\t\"1\"", Block(after, Alice));
            Assert.Contains("\"AllowAutoLogin\"\t\t\"1\"", Block(after, Alice));
            // Bob's file had no AutoLogin key: it isn't added for the others.
            Assert.DoesNotContain("\"AutoLogin\"", Block(after, Bob));
        }

        [Fact]
        public void The_others_keep_their_remember_me_so_switching_back_works()
        {
            var after = SteamAccounts.SignInAs(LoginUsers, Alice)!;
            Assert.Contains("\"RememberPassword\"\t\t\"1\"", Block(after, Bob));
            Assert.Contains("\"AllowAutoLogin\"\t\t\"1\"", Block(after, Bob));
            var back = SteamAccounts.SignInAs(after, Bob)!;
            Assert.True(SteamAccounts.Parse(back).Single(a => a.SteamId == Bob).MostRecent);
        }

        [Fact]
        public void Everything_else_in_the_file_stays_in_its_order()
        {
            var after = SteamAccounts.SignInAs(LoginUsers, Bob)!;
            // Bob is already the one: only AutoLogin is added to his entry.
            var keys = Block(after, Bob).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('"')).Skip(1).Select(l => l.Split('"')[1]).ToArray();
            Assert.Equal(new[] { "AccountName", "PersonaName", "RememberPassword", "WantsOfflineMode", "SkipOfflineModeWarning",
                "AllowAutoLogin", "MostRecent", "Timestamp", "AutoLogin" }, keys);
            Assert.Contains("\"PersonaName\"\t\t\"Alice \\\"Ace\\\"\"", after);
            Assert.Contains("\"Timestamp\"\t\t\"1765000000\"", after);
        }

        [Fact]
        public void An_account_the_file_lacks_changes_nothing()
        {
            Assert.Null(SteamAccounts.SignInAs(LoginUsers, "76561198000000009"));
        }

        [Fact]
        public void An_existing_autologin_value_of_newer_steam_is_turned_off_for_the_others()
        {
            var text = LoginUsers.Replace("\"MostRecent\"\t\t\"1\"", "\"MostRecent\"\t\t\"1\"\n\t\t\"AutoLogin\"\t\t\"1\"");
            var after = SteamAccounts.SignInAs(text, Alice)!;
            Assert.Contains("\"AutoLogin\"\t\t\"0\"", Block(after, Bob));
        }

        [Fact]
        public void The_registry_is_pointed_at_the_sign_in_name_with_remember_me()
        {
            var registry = new FakeRegistry { AutoLoginUser = "bob_alt", RememberPassword = 0 };
            var alice = SteamAccounts.Parse(LoginUsers)[0];
            SteamAccounts.PointRegistryAt(registry, alice);
            Assert.Equal("alice_main", registry.AutoLoginUser);
            Assert.Equal(1, registry.RememberPassword);
        }

        [Fact]
        public void Signed_in_follows_steams_active_user()
        {
            var bob = SteamAccounts.Parse(LoginUsers)[1];
            Assert.False(SteamAccounts.SignedInAs(new FakeRegistry { ActiveUser = 0 }, bob));
            Assert.False(SteamAccounts.SignedInAs(new FakeRegistry { ActiveUser = 1 }, bob));
            Assert.True(SteamAccounts.SignedInAs(new FakeRegistry { ActiveUser = bob.AccountId }, bob));
        }

        [Fact]
        public void The_current_account_is_the_active_one_then_autologin_then_most_recent()
        {
            var accounts = SteamAccounts.Parse(LoginUsers);
            Assert.Equal(Alice, SteamAccounts.Current(accounts, accounts[0].AccountId, "bob_alt")!.SteamId);
            Assert.Equal(Alice, SteamAccounts.Current(accounts, 0, "ALICE_MAIN")!.SteamId);
            Assert.Equal(Bob, SteamAccounts.Current(accounts, 0, null)!.SteamId);
            Assert.Equal(Bob, SteamAccounts.Current(accounts, 0, "someone_else")!.SteamId);
            // Steam signed in to an account the file doesn't list: none of these.
            Assert.Null(SteamAccounts.Current(accounts, 42, "bob_alt"));
        }

        // King26's report: a switch that stalled left Steam at its sign-in with AutoLoginUser already on the chosen
        // account, and the next Play took that for "already on it" and started the game on whatever account Steam got.

        [Fact]
        public void Only_a_running_steam_signed_in_to_the_account_needs_no_switch()
        {
            var bob = SteamAccounts.Parse(LoginUsers)[1];
            Assert.False(SteamAccounts.NeedsSwitch(true, bob.AccountId, bob));
            // Steam at its sign-in (signed in to nothing), whatever AutoLoginUser names.
            Assert.True(SteamAccounts.NeedsSwitch(true, 0, bob));
            // Steam closed: it is started and checked, not trusted to sign in by itself.
            Assert.True(SteamAccounts.NeedsSwitch(false, 0, bob));
            Assert.True(SteamAccounts.NeedsSwitch(false, bob.AccountId, bob)); // a value left by a Steam that was ended
            Assert.True(SteamAccounts.NeedsSwitch(true, 12345, bob));
        }

        [Fact]
        public void Forgetting_the_active_user_clears_a_value_left_behind()
        {
            var registry = new FakeRegistry { ActiveUser = 7 };
            registry.ForgetActiveUser();
            Assert.Equal(0u, registry.ActiveUser);
        }

        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

        [Fact]
        public void The_watch_ends_signed_in_as_soon_as_steam_has_the_account()
        {
            var watch = new SteamSignInWatch(42);
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(1), false, 0));
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(3), true, 0));
            Assert.Equal(SteamSignInOutcome.SignedIn, watch.Next(S(8), true, 42));
        }

        [Fact]
        public void Steam_up_but_signed_in_to_nothing_needs_its_sign_in()
        {
            var watch = new SteamSignInWatch(42);
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(2), true, 0));
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(2) + SteamSignInWatch.SignInLimit - S(1), true, 0));
            Assert.Equal(SteamSignInOutcome.NeedsSignIn, watch.Next(S(2) + SteamSignInWatch.SignInLimit, true, 0));
        }

        [Fact]
        public void Steam_on_another_account_stops_the_switch_after_a_moment()
        {
            var watch = new SteamSignInWatch(42);
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(5), true, 7));
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(5) + SteamSignInWatch.OtherLimit - S(1), true, 7));
            Assert.Equal(SteamSignInOutcome.OtherAccount, watch.Next(S(5) + SteamSignInWatch.OtherLimit, true, 7));
            Assert.Equal(7u, watch.OtherUser);
        }

        [Fact]
        public void A_brief_other_account_that_turns_into_the_right_one_is_fine()
        {
            var watch = new SteamSignInWatch(42);
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(5), true, 7));
            Assert.Equal(SteamSignInOutcome.SignedIn, watch.Next(S(7), true, 42));
        }

        [Fact]
        public void Steam_that_never_starts_is_reported()
        {
            var watch = new SteamSignInWatch(42);
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(SteamSignInWatch.StartLimit - S(1), false, 0));
            Assert.Equal(SteamSignInOutcome.DidNotStart, watch.Next(SteamSignInWatch.StartLimit, false, 0));
        }

        [Fact]
        public void Steam_restarting_itself_to_update_is_waited_for()
        {
            var watch = new SteamSignInWatch(42);
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(3), true, 0));
            // Gone past the start limit, after it was up: an update restart, not a failure to start.
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(SteamSignInWatch.StartLimit + S(5), false, 0));
            // Back up: the sign-in clock starts again from here.
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(40), true, 0));
            Assert.Equal(SteamSignInOutcome.SignedIn, watch.Next(S(60), true, 42));
        }

        [Fact]
        public void The_watch_gives_up_at_its_total_limit()
        {
            var watch = new SteamSignInWatch(42);
            Assert.Equal(SteamSignInOutcome.Waiting, watch.Next(S(1), true, 0));
            Assert.Equal(SteamSignInOutcome.DidNotStart, watch.Next(SteamSignInWatch.TotalLimit, false, 0));
        }

        private static string Block(string text, string id)
        {
            int start = text.IndexOf('"' + id + '"', System.StringComparison.Ordinal);
            int end = text.IndexOf("\t}", start, System.StringComparison.Ordinal);
            return text[start..end];
        }
    }
}
