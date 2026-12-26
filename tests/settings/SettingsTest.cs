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

        static async Task ArmDelete(string selector)
        {
            string result = await Eval("const b=q('" + selector + "');" + @"
                const before=b.getBoundingClientRect();
                b.click();
                const after=b.getBoundingClientRect(), style=getComputedStyle(b);
                const [r,g,blue]=style.backgroundColor.match(/\d+/g).map(Number);
                return b===q('.confirm-delete') && b.textContent==='确认删除？' &&
                    r>150 && g<100 && blue<100 && style.color==='rgb(255, 255, 255)' &&
                    ['x','y','width','height'].every(k=>Math.abs(before[k]-after[k])<1) &&
                    !q('#shy-dict-studio').inert && !q('.lib-acts .gold-btn');");
            if (result != "true") throw new Exception("Missing in-place red confirmation: " + selector);
        }

        static async Task ExerciseQuickInput()
        {
            var originalPage = page;
            string folder = Path.Combine(Root, "quick-data"), runtime = Path.Combine(folder, "matou-user.tsv");
            var store = new ProfileStore(folder);
            store.Initialize(true);
            string baseline = File.ReadAllText(runtime);
            int writes = 0;
            const string pieces = "Array.from(document.querySelectorAll('.quick-piece'),p=>p.textContent).join('｜')";
            const string output = "(q('.quick-output').value ?? q('.quick-output').textContent)";
            using (var form = new SettingsForm(delegate { ++writes; }, store, Path.Combine(Root, "quick-web")))
            try
            {
                page = form.Controls.OfType<WebView2>().Single();
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-8000, -8000);
                form.Show();
                await Wait("q('.lib-detail h3') && !q('#shy-dict-studio').inert");
                await Eval("click('[data-page=quick]')");
                await Wait("Array.from(document.querySelectorAll('.quick-slot kbd'),k=>k.textContent).join(',')==='1,2,3,4,5,6' && !q('.quick-text').value");
                await Eval(@"const list=q('.quick-library');
                    list.selectedIndex=[...list.options].findIndex(o=>o.textContent.includes('+') && o.textContent.includes('身体健康'));
                    list.dispatchEvent(new Event('change',{bubbles:true}))");
                await Wait(pieces + "==='你｜+｜里人｜身体健康'");
                await Eval("click('.quick-all');click('.quick-fire')");
                await Wait(output + "==='你'");
                await Eval("click('.quick-enter');click('.quick-enter');click('.quick-next')");
                await Wait(output + "==='+'");

                await Eval("set('.quick-text','下路没闪等我一起抓');click('.quick-each')");
                await Wait(pieces + "==='下｜路｜没｜闪｜等｜我｜一｜起｜抓'");
                await Eval("click('.quick-whole')");
                await Wait(pieces + "==='下路没闪等我一起抓'");
                await Eval("for(const i of [3,5]) document.querySelectorAll('.quick-cut')[i].click()");
                await Wait(pieces + "==='下路没闪｜等我｜一起抓'");
                const string change = "const b=q('.quick-change');b.click();b.dispatchEvent(new KeyboardEvent('keydown',";
                await Eval(change + "{key:'2',code:'Digit2',bubbles:true,cancelable:true}));b.blur()");
                await Wait("q('.quick-slot kbd').textContent==='1'");
                await Eval(change + "{key:'F6',code:'F6',bubbles:true,cancelable:true}))");
                await Wait("q('.quick-slot kbd').textContent==='F6' && !q('.quick-save').disabled");
                if (writes != 0 || File.ReadAllText(runtime) != baseline) throw new Exception("Quick trial altered the profile.");
                await Eval("click('.quick-save')");
                await Wait("!q('#shy-dict-studio').inert && q('.lib-notice').textContent.includes('已保存')");
                string saved = File.ReadAllText(runtime);
                if (writes != 1 || !saved.Contains("Q\tF6\t下路没闪\t等我\t一起抓\n") ||
                    ProfileCodec.Export(new ProfileStore(folder).Load()) != saved)
                    throw new Exception("Quick binding did not round-trip.");
                await Eval("click('[data-page=library]');click('[data-page=quick]')");
                await Wait("q('.quick-slot kbd').textContent==='F6' && " + pieces + "==='下路没闪｜等我｜一起抓'");
                await Eval("click('.quick-team');click('.quick-fire')");
                await Wait(output + "==='下路没闪'");
                await Snapshot("quick-input");
                await Eval("click('.quick-remove');click('.quick-remove')");
                await Wait("!q('#shy-dict-studio').inert && !q('.quick-text').value");
                if (writes != 2 || File.ReadAllText(runtime) != baseline)
                    throw new Exception("Unbinding changed the library or left a shortcut active.");
                Console.WriteLine("PASS quick defaults, library cuts, direct text, trial, conflict, rebind, persistence and removal");
            }
            finally { page = originalPage; }
        }

        static async Task ExerciseTransfer()
        {
            var originalPage = page;
            var store = new ProfileStore(Path.Combine(Root, "transfer-data"));
            store.Save(File.ReadAllText(Path.Combine(Root, "matou-profile.json")));
            string initial = store.Load(), before = ProfileCodec.Export(initial);
            int writes = 0, copies = 0, reads = 0;
            string buffer = null;
            using (var form = new SettingsForm(delegate { ++writes; }, store, Path.Combine(Root, "transfer-web")))
            try
            {
                form.ReadLibraryText = () => { ++reads; return buffer; };
                form.WriteLibraryText = s => { ++copies; buffer = s; };
                page = form.Controls.OfType<WebView2>().Single();
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-8000, -8000);
                form.Show();
                await Wait("q('.export-library') && !q('#shy-dict-studio').inert");
                await Eval("click('.export-library')");
                await Wait("q('.lib-transfer[open] h3')?.textContent==='导出全部词库？'");
                if (copies != 0 || reads != 0) throw new Exception("Unprompted clipboard access");
                await Eval("click('.lib-transfer[open] button')");
                await Wait("!q('.lib-transfer')");
                await Eval("click('.export-library');click('.lib-transfer[open] .gold-btn')");
                await Wait("q('.lib-notice').textContent.includes('已复制')");
                if (copies != 1 || !buffer.Contains("ABCD") || !buffer.Contains("推荐词库") || buffer.Contains("normalCount"))
                    throw new Exception("Export scope or settings leak");
                await Eval("click('.lib-groups [aria-label=推荐词库]');click('.export-library')");
                await Wait("q('.lib-notice').textContent.includes('已复制「推荐词库」')");
                if (copies != 2 || buffer.Contains("ABCD") || reads != 0 || writes != 0)
                    throw new Exception("Single group export failed");
                string exported = buffer;
                await Eval("click('.import-library')");
                await Wait("q('.lib-transfer[open]')?.innerText.includes('全部重复') && !q('.lib-transfer .gold-btn')");
                await Eval("click('.lib-transfer[open] button')");
                await Wait("!q('.lib-transfer')");
                buffer = "普通剪贴板内容";
                await Eval("click('.import-library')");
                await Wait("q('.lib-notice').innerText.includes('剪贴板') && !q('#shy-dict-studio').inert");
                if (writes != 0 || store.Load() != initial) throw new Exception("Invalid/duplicate clipboard changed data");
                // Delete only the word. Reimport into a new, unambiguously named library.
                await Eval("click('.lib-detail .discard');click('.lib-detail .discard')");
                await Wait("q('.lib-notice').innerText.includes('已删除原词') && !q('#shy-dict-studio').inert");
                string deleted = ProfileCodec.Export(store.Load());
                buffer = exported;
                await Eval("click('.import-library')");
                await Wait("q('.lib-transfer[open] .gold-btn') && q('.transfer-list').innerText.includes('推荐词库 (2)')");
                await Snapshot("import-preview");
                await Eval("click('.lib-transfer[open] button')");
                await Wait("!q('.lib-transfer')");
                if (writes != 1 || ProfileCodec.Export(store.Load()) != deleted) throw new Exception("Cancelled import saved");
                await Eval("click('.import-library')");
                await Wait("q('.lib-transfer[open] .gold-btn')");
                buffer = "Clipboard changed after preview";
                await Eval("click('.lib-transfer[open] .gold-btn')");
                await Wait("q('.lib-acts button')?.textContent==='撤销' && q('.vrow .word')?.textContent==='你│+│里人│身体健康'");
                if (reads != 4 || writes != 2 || !store.Load().Contains("推荐词库 (2)") ||
                    !store.Load().Contains("\"normalCount\":6") || ProfileCodec.Export(store.Load()) != before)
                    throw new Exception("Preview was not imported intact");
                await Snapshot("imported");
                await Eval("click('.lib-acts button')");
                await Wait("q('.lib-notice').innerText.includes('修改已撤销')");
                if (writes != 3 || ProfileCodec.Export(store.Load()) != deleted || store.Load().Contains("推荐词库 (2)"))
                    throw new Exception("Import undo failed");
                Console.WriteLine("PASS isolated dictionary copy, paste, preview, duplicate, cancel, import, preferences and undo");
            }
            finally { page = originalPage; }
        }

        static async Task ExerciseRename(ProfileStore store, string folder)
        {
            string original = store.Load();
            await Wait("q('.rename-group')?.innerText==='重命名词库' && !q('.rename-group').disabled");
            await Snapshot("library-actions");
            await Eval("click('.rename-group')");
            await Wait("q('.lib-groups .lib-form input')?.value==='推荐词库' && " +
                "q('.lib-groups input').selectionStart===0 && q('.lib-groups input').selectionEnd===4");
            await Snapshot("library-rename");
            const string submit = "set('.lib-groups .lib-form input','{0}');click('.lib-groups .lib-form .gold-btn')";
            foreach (string name in new[] { "   ", "我的词库", "全部词库" })
            {
                await Eval(string.Format(submit, name));
                await Wait("q('.lib-groups .lib-form input') && q('.lib-notice').innerText.includes('不重复') && !q('#shy-dict-studio').inert");
                if (store.Load() != original) throw new Exception("Accepted invalid library name: " + name);
            }
            await Eval(string.Format(submit, "对局常用语"));
            await Wait("q('.lib-groups [aria-label=对局常用语]')?.getAttribute('aria-pressed')==='true' && " +
                "q('.vrow .word')?.textContent==='你│+│里人│身体健康' && !q('#shy-dict-studio').inert");
            if (new ProfileStore(folder).Load() != original.Replace("推荐词库", "对局常用语"))
                throw new Exception("Renaming changed more than the library name or failed to persist.");
            await ArmDelete(".group-actions .discard");
            await GuideKey("Escape");
            await Wait("!q('.confirm-delete') && q('.lib-groups [aria-label=对局常用语]')");
            Console.WriteLine("PASS library rename validation, reload, content preservation and cancelled deletion");
        }

        static async Task ExerciseDeletion()
        {
            // Work on a second copy of the two-library fixture. Its saves and
            // backup rotation must not affect the other WebView tests.
            var settings = page;
            string folder = Path.Combine(Root, "delete-data");
            var store = new ProfileStore(folder);
            store.Save(File.ReadAllText(Path.Combine(Root, "matou-profile.json")));
            string runtime = Path.Combine(folder, "matou-user.tsv");
            string baseline = File.ReadAllText(runtime);
            const string word = ".lib-detail .lib-inline .discard";
            const string result = ".vrow .lib-actions .discard";
            const string group = ".group-actions .discard";
            const string selected = "q('.lib-detail h3')?.textContent==='你家里人身体健康'";
            int writes = 0;
            using (var form = new SettingsForm(delegate { ++writes; }, store, Path.Combine(Root, "delete-web")))
            try
            {
                page = form.Controls.OfType<WebView2>().Single();
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-8000, -8000);
                form.Show();
                await Wait("q('.lib-groups [aria-label=推荐词库]') && !q('#shy-dict-studio').inert");
                await Eval("click('.lib-groups [aria-label=推荐词库]')");
                await Wait(selected);
                await ArmDelete(word);
                await Snapshot("confirm-delete");
                await GuideKey("Escape");
                await Wait("!q('.confirm-delete') && q('" + word + "').textContent==='删除原词'");
                await ArmDelete(result);
                await Eval("click('.lib-meta')");
                await Wait("!q('.confirm-delete')");
                await ArmDelete(group);
                await Eval("click('.lib-groups [aria-label=我的词库]')");
                await Wait("!q('.confirm-delete') && q('.lib-detail h3')?.textContent==='ABCD'");
                await Eval("click('.lib-groups [aria-label=推荐词库]')");
                await ArmDelete(word);
                await Eval("window.dispatchEvent(new Event('blur'))");
                await Wait("!q('.confirm-delete')");
                await ArmDelete(word);
                await Task.Delay(5200);
                await Wait("!q('.confirm-delete')");
                if (writes != 0 || File.ReadAllText(runtime) != baseline)
                    throw new Exception("Cancelled deletion was persisted.");

                foreach (string selector in new[] { result, word, group })
                {
                    int prior = writes;
                    await ArmDelete(selector);
                    await Eval("click('" + selector + "')");
                    await Wait("q('.lib-acts button')?.textContent==='撤销' && !q('#shy-dict-studio').inert");
                    string deleted = File.ReadAllText(runtime), json = store.Load();
                    if (writes != prior + 1 || deleted.Contains("W\t你家里人身体健康\t") ||
                        !deleted.Contains("W\tABCD\tXYZM\tXY\tZ\tM") ||
                        deleted.Contains("T\t你家里人身体健康\t") != (selector == result) ||
                        json.Contains("推荐词库") != (selector != group))
                        throw new Exception("Unexpected persisted deletion scope: " + selector);
                    await Eval("click('.lib-acts button')");
                    await Wait(selected + " && q('.vrow .word')?.textContent==='你│+│里人│身体健康' && !q('#shy-dict-studio').inert");
                    if (writes != prior + 2 || File.ReadAllText(runtime) != baseline ||
                        ProfileCodec.Export(store.Load()) != baseline)
                        throw new Exception("Undo did not restore the dictionary: " + selector);
                }
                Console.WriteLine("PASS same-button deletion, cancellation, timeout, delete scopes and undo");
                await ExerciseRename(store, folder);
            }
            finally { page = settings; }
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
                for (int n = 0; !guide.TutorialReady && n < 50; ++n) await Task.Delay(80);
                if (!guide.TutorialReady || !guide.Visible) throw new Exception("No visible tutorial acknowledgement.");
                await Snapshot("tutorial-intro");
                await Eval("click('#guide [data-begin]')");
                await Wait("q('#guide[data-mode=add] [data-tour-add]')?.getClientRects().length && " +
                    "q('[data-new-view] img').naturalWidth===1004 && q('.lib-editor').hidden");
                await Snapshot("tutorial-library-new");
                await Eval("click('[data-tour-add]')");
                await Wait("q('[data-fill]').innerText==='填入示例' && q('[data-fill]').getBoundingClientRect().height>=44 && " +
                    "parseFloat(getComputedStyle(q('[data-fill]')).fontSize)>=17");
                await Snapshot("tutorial-fill");
                await Eval("click('[data-fill]')");
                await Wait("q('[data-from]').value==='你家里人身体健康' && q('[data-to]').value==='你+里人身体健康' && !q('[data-expand]').disabled");
                await Wait("!q('[data-fill]').getClientRects().length");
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
                await Wait("q('#guide[data-mode=edit] [data-tour-edit]')?.getClientRects().length && " +
                    "q('[data-edit-view] img').naturalWidth===1004 && q('.lib-editor').hidden");
                await Snapshot("tutorial-library-edit");
                await Eval("click('[data-tour-edit]')");
                await Wait("q('#guide[data-mode=review] [data-go-chat]')?.getClientRects().length && " +
                    "q('.lib-editor').inert && q('.cuts').getClientRects().length && " +
                    "document.querySelectorAll('.cut[aria-pressed=true]').length===3 && " +
                    "Array.from(document.querySelectorAll('.cell .target'), el=>el.textContent).join('｜')===" +
                    "'你｜你｜家｜+｜里人｜里人｜身体健康｜身体健康'");
                await Snapshot("tutorial-library-review");
                await Eval("click('[data-go-chat]')");
                const string reminder = "q('.guide-ime-check')?.getClientRects().length>0 && " +
                    "q('.guide-ime-check').innerText.includes('马头输入法') && q('.guide-ime-check').innerText.includes('中文模式')";
                for (int round = 0; round < 2; ++round)
                {
                    await Wait(reminder + " && q('#guide[data-mode=chat]') && !q('.sent span')");
                    await GuideKey("Enter");
                    await Wait(reminder + " && q('[data-fill]').innerText==='填入拼音' && q('[data-fill]').getClientRects().length");
                    if (round == 0) await Snapshot("tutorial-spelling");
                    await Eval("click('[data-fill]')");
                    await Wait("q('.screen img')?.naturalWidth > 100 && !q('.guide-ime-check').getClientRects().length");
                    if (round == 0) await Snapshot("tutorial-chat");
                    await Wait("q('.keys .suggest').dataset.key==='Space' && q('.guide-instruction').textContent.includes('空格')");
                    foreach (var part in new[] { "你", "+", "里人", "身体健康" })
                    {
                        if (part != "你") await GuideKey("Enter");
                        await GuideKey(" ");
                        await Wait("q('.chat input').value==='" + part + "'");
                        await GuideKey("Enter");
                    }
                    await Wait("Array.from(document.querySelectorAll('.sent span'),n=>n.textContent).join('｜')===" +
                        "'你｜+｜里人｜身体健康' && q('#guide [data-tips]')?.getClientRects().length");
                    if (round == 0) await Snapshot("tutorial-completed");
                    await Eval("click('#guide [data-tips]')");
                    await Wait(@"q('#guide[data-mode=tips] .guide-steps li:nth-child(4)[aria-current=step]') &&
                        q('#guide [data-finish]')?.getClientRects().length &&
                        ['常用词拼音','下路没闪','导入','导出'].every(t=>q('.guide-tips').innerText.includes(t)) &&
                        document.querySelectorAll('.guide-tips button[data-zoom]').length===2 &&
                        Array.from(document.querySelectorAll('.guide-tips button[data-zoom]')).every(b=>
                            b.getClientRects().length && b.querySelector('img')?.naturalWidth>0)");
                    if (round == 1) break;
                    await Snapshot("tutorial-tips");
                    for (int i = 0; i < 2; ++i)
                    {
                        await Eval("document.querySelectorAll('.guide-tips button[data-zoom]')[" + i + "].click()");
                        await Wait("q('dialog.guide-zoom[open] img')?.naturalWidth>0 && q('dialog.guide-zoom img').src===" +
                            "document.querySelectorAll('.guide-tips button[data-zoom] img')[" + i + "].src");
                        await Eval("click('dialog.guide-zoom [data-collapse]')");
                        await Wait("!q('dialog.guide-zoom[open]')");
                    }
                    await Eval("click('#guide [data-restart]')");
                }
                // Return from ExecuteScriptAsync before the close action disposes the WebView.
                await Eval("setTimeout(()=>click('#guide [data-finish]'),0)");
                for (int n = 0; !guide.IsDisposed && n < 50; ++n) await Task.Delay(80);
                if (!guide.IsDisposed) throw new Exception("Finish did not close the tutorial.");
            }
            page = settings;
            await Wait("q('[data-normal-count]').value==='6'");
            foreach (var file in files)
                if (!File.ReadAllBytes(file.Key).SequenceEqual(file.Value))
                    throw new Exception("Tutorial changed profile data: " + file.Key);
            Console.WriteLine("PASS tutorial grid, segmentation, chat, dictionary tips, zoom, replay, finish and unchanged profile");
        }

        static async Task CheckProtectionHint(string selector, string screenshot)
        {
            await Wait("(()=>{const box=q('" + selector + "'), help=document.getElementById(box?.getAttribute('aria-describedby'));" +
                "return box?.getClientRects().length && help?.matches('.protect-help') && " +
                "help.getClientRects().length && help.innerText.includes('保留原文') && help.innerText.includes('所有词库')})()");
            await Snapshot(screenshot);
        }

        static async Task Exercise(ProfileStore store)
        {
            await Wait("q('.lib-detail h3') && !q('#shy-dict-studio').inert");
            await Eval("window.logoCheck=new Image();logoCheck.src=getComputedStyle(q('.lib-name span')).backgroundImage.slice(5,-2)");
            await Wait("window.logoCheck?.naturalWidth===1254");
            await Wait("q('.lib-detail h3').innerText==='你家里人身体健康' && q('.vrow .word').textContent==='你│+│里人│身体健康'");
            await Wait("q('.rename-group')?.disabled");
            await Snapshot("home");
            await Eval("click('.lib-detail .lib-inline button')");
            await CheckProtectionHint(".lib-detail .lib-form input[type=checkbox]", "protect-original");
            await Eval("click('.lib-detail .lib-form .lib-inline button')");
            await Wait("q('.vrow .lib-actions button')?.innerText==='编辑与分段'");
            await Eval("click('.vrow .lib-actions button')");
            await Wait("q('[data-enable]').checked && q('.pieces').children.length===4 && " +
                "q('.cuts').getClientRects().length && document.querySelectorAll('.cut[aria-pressed=true]').length===3");
            await Wait("q('.screen img')?.naturalHeight>290 && q('.keys .suggest small').textContent==='填入首段'");
            await Eval("click('[data-key=\"1\"]')");
            await Wait("q('.chat input').value==='你家里人身体健康'");
            await Eval("click('[data-replay]');q('.chat input').dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowUp'}));click('[data-key=Space]')");
            await Wait("q('.chat input').value==='你家'");
            await Eval("click('[data-replay]');click('[data-key=\"3\"]')");
            await Wait("q('.chat input').value==='' && q('.keys .suggest').dataset.key==='Space' && q('.screen img')?.naturalWidth>100");
            await Eval("click('[data-key=Space]')");
            await Wait("q('.chat input').value==='你'");
            await Eval("click('[data-replay]');click('[data-key=Space]')");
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
            await Eval("click('.new-word')");
            await CheckProtectionHint("[data-protected]", "protect-new");
            await Eval("set('[data-from]','ABCD');set('[data-to]','④⚡🐉')");
            await Wait("q('.save').disabled && q('.entry-issue').innerText.includes('□')");
            await Eval("set('[data-to]','XYZM');click('[data-expand]');click('[data-key=Space]')");
            await Wait("q('.chat input').value==='XYZM' && q('.sent').hidden");
            await Eval("document.querySelectorAll('.cut')[1].click();document.querySelectorAll('.cut')[2].click()");
            await Wait("q('.screen img')?.naturalWidth>100 && q('.pieces').children.length===3");
            await Snapshot("split");
            await Eval("click('[data-key=Space]')");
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
            await Wait("q('[data-page=support]').textContent==='好活当赏'");
            await Eval("click('[data-page=support]')");
            await Wait(@"q('.support-center h3')?.textContent==='感谢你支持马头输入法' &&
                q('.support-body').children.length===3 &&
                document.querySelectorAll('.support-horses').length===2 &&
                [...document.querySelectorAll('.support-horses')].every(row=>row.children.length===4 &&
                    [...row.children].every(img=>img.src.endsWith('/shyhorse.gif') && img.naturalWidth>0)) &&
                q('.support-code:first-child figcaption')?.textContent==='支付宝' &&
                q('.support-code:last-child figcaption')?.textContent==='微信' &&
                q('.alipay img')?.src.endsWith('/alipay.jpg') && q('.wechat img')?.src.endsWith('/wechat.jpg') &&
                q('.alipay img').naturalWidth>0 && q('.wechat img').naturalWidth>0");
            await Snapshot("support");
            await Eval("click('.support-center .gold-btn')");
            await Wait("q('[data-page=position]').getAttribute('aria-pressed')==='true' && !q('.support-body')");
            await Eval("click('[data-page=keys]')");
            await Snapshot("keys");
            await Eval("click('[data-page=general]')");
            await Wait("q('[data-normal-count]').value==='2' && document.querySelectorAll('.candidate-slots .rewrite').length===4");
            await Snapshot("general");
            await Wait("q('[data-auto-segment]').checked && q('.lib-other .gold-btn').disabled");
            await Eval("click('[data-auto-segment]')");
            await Wait("!q('.lib-other .gold-btn').disabled && q('.lib-notice').textContent.includes('未保存')");
            int beforeCredits = saves;
            await Eval("click('[aria-controls=credits]')");
            await Wait(@"q('#credits:modal') && q('[aria-controls=credits]').textContent==='特别鸣谢' &&
                q('#credits-title').innerText==='特别鸣谢' && q('#credits-title + small')?.innerText==='测试及默认词库配置' &&
                q('#credits strong').innerText==='蚂蟥' && q('#credits .credits-account span').innerText==='5748473' &&
                q('#credits p').innerText==='谢谢你对保护家人做出的贡献' &&
                q('[aria-controls=credits]').nextElementSibling===q('[data-page=support]')");
            await Snapshot("credits");
            await Eval("click('#credits button')");
            await Wait(@"!q('#credits').open && q('[data-page=general]').getAttribute('aria-pressed')==='true' &&
                !q('[data-auto-segment]').checked && !q('.lib-other .gold-btn').disabled &&
                q('.lib-notice').textContent.includes('未保存')");
            if (saves != beforeCredits) throw new Exception("Credits dialog saved a draft");
            Console.WriteLine("PASS credits modal, Bilibili UID and unchanged settings draft");
            await Eval("click('.lib-other .gold-btn')");
            await Wait("!q('#shy-dict-studio').inert && q('.lib-other .gold-btn').disabled && !q('[data-auto-segment]').checked");
            var runtime = Path.Combine(Root,"matou-user.tsv");
            if (!store.Load().Contains("\"autoSegment\":false") || !File.ReadAllLines(runtime).Contains("A\t0"))
                throw new Exception("Auto segment preference not persisted");
            await Eval("click('[data-page=library]');click('.vrow .lib-actions button');click('[data-key=Space]')");
            await Wait("q('.chat input').value==='' && q('.keys .suggest').dataset.key==='Tab'");
            await Eval("click('[data-key=Tab]')");
            await Wait("q('.chat input').value===q('.part span').textContent");
            await Eval("click('.back-home');click('[data-page=general]');click('.lib-other .lib-row button')");
            await Wait("q('[data-auto-segment]').checked && !q('.lib-other .gold-btn').disabled");
            await Eval("click('.lib-other .gold-btn')");
            await Wait("!q('#shy-dict-studio').inert && q('.lib-other .gold-btn').disabled");
            if (File.ReadAllLines(runtime).Contains("A\t0")) throw new Exception("Reset did not enable automatic segmentation");
            Console.WriteLine("PASS one-space split, explicit and arrow selection, single piece, opt-out and restore");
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
            await Wait("q('[data-normal-count]').value==='6' && q('.general-slogan')?.textContent==='马虽羞涩，言语犀利'");
            await Eval("click('[data-page=support]');click('.support-center .gold-btn')");
            await Wait("q('.general-slogan') && q('[data-normal-count]').value==='6' && !q('.support-body')");
            await Eval("click('[data-page=library]');click('.vrow .lib-actions button')");
            await Wait("!q('.trial-normal-only').hidden && q('.keys .suggest small').textContent==='选中普通词'");
            await Eval("click('[data-key=Space]')");
            await Wait("q('.chat input').value===q('[data-from]').value");
            await Eval("click('.back-home');click('[data-page=general]')");
            Console.WriteLine("PASS payment images, four animated horses per side, return navigation and general slogan");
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
                    try { await Exercise(store); await ExerciseQuickInput(); await ExerciseTransfer(); await ExerciseDeletion(); await ExerciseTutorial(store); result=0; }
                    catch (Exception ex) { Console.Error.WriteLine(ex); }
                    finally { form.Dispose(); Application.ExitThread(); }
                };
                Application.Run(form);
            }
            return result;
        }
    }
}
