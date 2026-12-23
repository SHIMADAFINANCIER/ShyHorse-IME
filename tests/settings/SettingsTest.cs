using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Matou
{
    // Exercise the compiled app's embedded page, native renderers and disk bridge together.
    // This runner does not open the tray, attach to Rime, or send real keyboard events.
    internal static class SettingsTest
    {
        static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings-" + Guid.NewGuid().ToString("N"));
        static WebView2 page;
        static int saves, result = 1;

        static async Task<string> Eval(string body)
        {
            return await page.ExecuteScriptAsync("(()=>{const q=s=>document.querySelector(s); " +
                "const click=s=>q(s).click();const set=(s,t)=>{let n=q(s);n.value=t;n.dispatchEvent(new Event('input',{bubbles:true}))};" +
                body + "})()");
        }

        static async Task Wait(string condition)
        {
            for (int i=0; i<100; ++i)
            {
                if (page.CoreWebView2 != null && await Eval("return !!(" + condition + ")") == "true") return;
                await Task.Delay(80);
            }
            var status = page.Parent.Controls.OfType<Label>().First();
            string info = page.CoreWebView2 == null ? "" : await Eval("return document.body.innerText.slice(-300)");
            throw new Exception("Timeout: " + condition + " / " + status.Text + " / " + info);
        }

        static async Task Snapshot(string name)
        {
            await Task.Delay(130);
            using (var file = File.Create(Path.Combine(Root,name+".png")))
                await page.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }

        static Task GuideKey(string key)
        {
            return Eval("document.dispatchEvent(new KeyboardEvent('keydown',{key:'" + key +
                "',bubbles:true,cancelable:true}))");
        }

        static async Task ExerciseTutorial(ProfileStore store)
        {
            // Leave the real editor open with its saved six-normal-candidate
            // profile. The guide uses its own example and ordinary defaults.
            var settings = page;
            var files = new[] { "matou-profile.json", "matou-profile.json.bak", "matou-user.tsv" }
                .ToDictionary(name => Path.Combine(Root, name), name => File.ReadAllBytes(Path.Combine(Root, name)));
            using (var guide = new SettingsForm(null, store, Path.Combine(Root, "guide-web"), true))
            {
                guide.ShowInTaskbar = false;
                guide.StartPosition = FormStartPosition.Manual;
                guide.Location = new Point(-8000, -8000);
                page = guide.Controls.OfType<WebView2>().Single();
                guide.Show();
                await Wait("q('#guide [data-begin]') && q('#guide .guide-tray img')?.naturalWidth > 0");
                await Snapshot("tutorial-intro");
                await Eval("click('#guide [data-begin]');click('[data-fill]')");
                await Wait("q('[data-from]').value==='你家里人身体健康' && q('[data-to]').value==='你+里人身体健康' && !q('[data-expand]').disabled");
                await Snapshot("tutorial-text");
                await Eval("click('[data-expand]');for(const color of ['green','red'])" +
                    "for(let i=0;i<3;++i)click('.adjust .'+color+' [data-add]')");
                await Wait("document.querySelectorAll('.cell .target').length===8");
                // Use the accessible click path to select each range and place it
                // without assuming anything about DPI, cell width or window size.
                await Eval(@"
                    for (const row of [0,1]) {
                      const letter = i => click('.letters button[data-side=""'+row+'""][data-index=""'+i+'""]');
                      for (const [col,[first,last]] of [[0,0],[1,1],[2,3],[4,7]].entries()) {
                        letter(first);
                        if (last!==first) letter(last);
                        click('.cell[data-row=""'+row+'""][data-col=""'+col+'""] .target');
                      }
                    }");
                await Wait("Array.from(document.querySelectorAll('.cell .target'), el=>el.textContent).join('｜')===" +
                    "'你｜你｜家｜+｜里人｜里人｜身体健康｜身体健康'");
                await Snapshot("tutorial-grid");
                await Eval("click('[data-follow]')");
                await Wait("!q('.save').disabled && document.querySelectorAll('.cut[aria-pressed=true]').length===3");
                await Snapshot("tutorial-split");
                await Eval("click('.save')");
                await GuideKey("Enter");
                await Eval("click('[data-fill]')");
                await Wait("q('.screen img')?.naturalWidth > 100");
                await Snapshot("tutorial-chat");
                await GuideKey("3");
                await GuideKey("Tab");
                foreach (var part in new[] { "你", "+", "里人", "身体健康" })
                {
                    if (part != "你") { await GuideKey("Enter"); await GuideKey(" "); }
                    await Wait("q('.chat input').value==='" + part + "'");
                    await GuideKey("Enter");
                }
                await Wait("Array.from(document.querySelectorAll('.sent span'),n=>n.textContent).join('｜')===" +
                    "'你｜+｜里人｜身体健康' && q('#guide [data-finish]')?.hidden===false");
                await Snapshot("tutorial-completed");
            }
            page = settings;
            await Wait("q('[data-normal-count]').value==='6'");
            foreach (var file in files)
                if (!File.ReadAllBytes(file.Key).SequenceEqual(file.Value))
                    throw new Exception("Tutorial changed profile data: " + file.Key);
            Console.WriteLine("PASS tutorial grid, segmentation, four simulated messages and unchanged profile");
        }

        static async Task Exercise(ProfileStore store)
        {
            await Wait("q('.lib-detail h3') && !q('#shy-dict-studio').inert");
            await Eval("window.logoCheck=new Image();logoCheck.src=getComputedStyle(q('.lib-name span')).backgroundImage.slice(5,-2)");
            await Wait("window.logoCheck?.naturalWidth===1254");
            await Wait("q('.lib-detail h3').innerText==='你家里人身体健康' && q('.vrow .word').textContent==='你│+│里人│身体健康'");
            await Snapshot("home");
            await Eval("click('.vrow .lib-actions button')");
            await Wait("q('[data-enable]').checked && q('.pieces').children.length===4");
            await Eval("click('[data-key=Space]');click('[data-key=Tab]')");
            await Wait("q('.chat input').value==='你'");
            foreach (var part in new[] { "+", "里人", "身体健康" })
            {
                await Eval("click('[data-key=Enter]');click('[data-key=Enter]');click('[data-key=Space]')");
                await Wait("q('.chat input').value==='" + part + "'");
            }
            await Eval("click('[data-key=Enter]')");
            await Wait("Array.from(document.querySelectorAll('.sent span'),n=>n.textContent).join('｜')==='你｜+｜里人｜身体健康'");
            await Eval("click('.back-home')");
            await Wait("q('.lib-editor').hidden");
            Console.WriteLine("PASS default preview and four manually sent trial messages");
            await Eval("click('.new-word');set('[data-from]','ABCD');set('[data-to]','④⚡🐉')");
            await Wait("q('.save').disabled && q('.entry-issue').innerText.includes('□')");
            await Eval("set('[data-to]','XYZM');click('[data-expand]');document.querySelectorAll('.cut')[1].click();document.querySelectorAll('.cut')[2].click()");
            await Wait("q('.screen img')?.naturalWidth>100 && q('.pieces').children.length===3");
            await Snapshot("split");
            await Eval("click('[data-key=Space]');click('[data-key=Tab]')");
            await Wait("q('.chat input').value==='XY'");
            await Eval("click('.save')");
            await Wait("q('.lib-editor').hidden && q('.lib-notice').innerText.includes('已保存')");
            if (!File.ReadAllLines(Path.Combine(Root,"matou-user.tsv")).Contains("W\tABCD\tXYZM\tXY\tZ\tM"))
                throw new Exception("The IME snapshot is not synchronized.");
            await Eval("click('[data-page=position]')");
            await Wait("q('.pos-stage img')?.naturalWidth>100");
            await Snapshot("position");
            await Eval("const s=q('input[type=range]');s.value=81;s.dispatchEvent(new Event('input'));click('.pos-save .gold-btn')");
            await Wait("q('.lib-notice').innerText.includes('已保存')");
            if (!store.Load().Contains("\"x\":81") || saves != 2) throw new Exception("Position not saved.");
            await Eval("click('[data-page=support]')");
            await Wait("q('.lib-other').innerText.includes('二维码')");
            await Eval("click('[data-page=keys]')");
            await Snapshot("keys");
            await Eval("click('[data-page=general]')");
            await Wait("q('[data-normal-count]').value==='2' && document.querySelectorAll('.candidate-slots .rewrite').length===4");
            await Snapshot("general");
            foreach (int n in new[] { 1, 3, 4, 5, 6 })
            {
                await Eval("set('[data-normal-count]'," + n + ")");
                await Wait("document.querySelectorAll('.candidate-slots .rewrite').length===" + (6-n));
                await Eval("click('.lib-other .gold-btn')");
                await Wait("q('.lib-notice').innerText.includes('已保存') && !q('#shy-dict-studio').inert");
                if (!File.ReadAllLines(Path.Combine(Root,"matou-user.tsv")).Contains("N\t" + n))
                    throw new Exception("Missing ordinary candidate count " + n);
                if (n==1 || n==6) await Snapshot("ratio-" + n);
            }
            await Eval("click('[data-page=keys]');click('[data-page=general]')");
            await Wait("q('[data-normal-count]').value==='6'");
            Console.WriteLine("PASS settings host, native preview, glyph check, segmentation, position, six ratios and persistence");
        }

        [STAThread]
        static int Main()
        {
            Application.EnableVisualStyles();
            Directory.CreateDirectory(Root);
            Console.WriteLine("Isolated test directory: " + Root);
            var store = new ProfileStore(Root);
            store.Initialize(true);
            using (var sample = GameCandidateWindow.Preview(2560,1440,2,PanelContext.Sample))
                sample.Save(Path.Combine(Root,"candidate.png"),ImageFormat.Png);
            using (var form = new SettingsForm(delegate { ++saves; }, store, Path.Combine(Root,"web")))
            {
                page = form.Controls.OfType<WebView2>().Single();
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-8000,-8000);
                form.Shown += async delegate {
                    try { await Exercise(store); await ExerciseTutorial(store); result=0; }
                    catch (Exception ex) { Console.Error.WriteLine(ex); }
                    finally { form.Dispose(); Application.ExitThread(); }
                };
                Application.Run(form);
            }
            return result;
        }
    }
}
