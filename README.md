# Manga Reader

Turns any Windows PC into a private manga, comic and light novel library for your home. Put your books in a folder, start the app, and read them in the browser on your tablet, phone or another computer. Nothing is installed on those devices, and your books are never uploaded anywhere.

- Opens PDF, EPUB, CBZ, ZIP and folders of images
- Manga pages turn right to left, with two pages side by side on a wide screen
- Webcomics scroll from top to bottom, and the next chapter joins on
- EPUB novels get Kindle-style pages, with your choice of text size, font and page color
- Your place is saved on the PC, so you can stop on one device and carry on from another

It was designed for the iPad first, and tested mostly in an iPad-size Safari-type browser. It should work in any up-to-date browser.

## What you need

- A 64-bit Windows PC that stays on while you read. A desktop, laptop or mini PC is fine. It was built and tested on Windows 11. There is nothing else to install on it.
- A device with a web browser, on the same home network as the PC.

## Set it up

**1. Download it.** On GitHub, choose **Code > Download ZIP** and unzip it where you want to keep it. Or use `git clone`.

**2. Add your books.** Make a folder named `Library` next to `Manga Reader.cmd`, and make a folder inside it for each category, such as `Manga`. See [Add books](#add-books).

**3. Start it.** Double-click **Manga Reader.cmd**. Windows may warn you because the app isn't signed; to continue, choose **More info > Run anyway**. Keep the window open, because closing it stops the site.

**4. Let your devices in.** Windows may ask whether to allow Manga Reader on your network. Allow **Private networks** only. If it doesn't ask, or your devices can't connect, see [Firewall](#firewall).

**5. Open it on your device.** The window on the PC lists the addresses to use. They look like this:

    http://192.168.1.50:8200
    http://your-pc-name.local:8200

The first one can change when your router hands out new addresses. The one ending in `.local` stays the same, but some devices can't open it. On the PC itself, use `http://localhost:8200`.

**6. Put it on your home screen (optional).**

- **iPad and iPhone:** in Safari, tap **Share > Add to Home Screen**. Opened from that icon, it fills the screen like an app.
- **Android:** in Chrome, open the menu and choose **Add to Home screen**.

## Add books

Copy them into `Library`. New books appear by themselves within a few seconds.

    Library/
      Manga/
        Some Series/
          cover.jpg               optional, your own cover
          Volume 1.pdf
          Volume 2.epub
        Another Series/
          Volume 1/
            Chapter 1.cbz
            Chapter 2/            a folder of images is a chapter too
        One Shot.pdf
      Webcomics/
      Light Novels/

- **Categories:** each folder directly inside `Library` is a category, and you can name it anything. The name sets how its books read. Names containing "webcomic", "webtoon", "manhwa" or "manhua" scroll from top to bottom, names containing "novel" or "book" turn left to right, and the rest turn right to left unless the book says otherwise.
- **Order:** chapters are sorted by name, and numbers count as numbers, so `Chapter 2` comes before `Chapter 10`. Use the same naming pattern throughout a series.
- **Covers:** the cover is the first page of the first chapter. To choose your own, put a `cover.jpg` in the series folder.
- **Loose files:** files that differ only by number, such as `Title v01.pdf` and `Title v02.pdf`, are grouped into one series.
- **Image types:** JPG, PNG, WebP, AVIF and GIF.
- **DRM:** books locked with DRM can't be opened.

## Reading

| | Touch | Keyboard |
|---|---|---|
| Turn the page | Swipe, or tap the left or right edge | Arrows or Space |
| Show or hide the bars | Tap the middle | `m` |
| Zoom | Pinch, or double-tap the middle | |
| Two pages | Turn the device on its side | |
| Next or previous chapter | Keep going past the last page, or use the arrows at the bottom | `n` or `p` |
| Close the book | Use the back button in the top bar | Esc |

In manga, the next page is on the left. In novels, it's on the right. You can change the direction in the reader's settings, and it's remembered for each series.

## Settings

To change these, open `Manga Reader.cmd` in Notepad and add them to the end of the line that starts the app:

    "app\MangaReader.exe" --port 8300 --library "D:\Books"

| Option | What it does | Normally |
|---|---|---|
| `--port` | The number at the end of the address | `8200` |
| `--library` | The folder your books are in | `Library`, next to `Manga Reader.cmd` |

### Start it automatically

1. Right-click **Manga Reader.cmd** and choose **Show more options > Create shortcut**.
2. Press **Win+R**, type `shell:startup` and press Enter.
3. Move the shortcut into the folder that opens.

It then starts whenever you sign in to Windows. To keep its window out of the way, open the shortcut's **Properties** and set **Run** to **Minimized**.

### Firewall

To let in only devices on your own network, open **Command Prompt** as administrator and run this, with the path to your copy:

    netsh advfirewall firewall add rule name="Manga Reader (home network only)" dir=in action=allow protocol=TCP localport=8200 profile=private remoteip=localsubnet program="C:\path\to\manga-reader\app\MangaReader.exe"

The rule needs your network to be set to **Private** in Windows Settings > Network & internet. If you change the port or move the folder, add the rule again.

## Privacy and safety

- There is no password. Anyone on your network can open the site, read the books and change the saved places.
- The app turns away addresses outside your home network. Don't forward its port on your router, and don't use it on public Wi-Fi.
- The connection is plain `http`, so it isn't encrypted. Devices have to be on your network to read; there's no offline reading.

## If something doesn't work

| Problem | Try this |
|---|---|
| Windows blocks the app | It isn't signed, so Windows may not trust it. Choose **More info > Run anyway**. |
| It works on the PC but not on other devices | Check that both are on the same network, that it's set to Private, and the [firewall](#firewall). If you chose Cancel when Windows asked, delete the blocking "MangaReader" rules in Windows Defender Firewall first. A VPN on either device can also get in the way. |
| It stopped working after a while | Check that the PC is awake and the window is still open. Then look at the window for a new address. |
| It says it's already running | Another copy is open, or another app uses port 8200. Close it, or choose another [port](#settings). |
| A book lost its place | Places follow the file name, so renaming or moving a book resets them. |
| The screen dims on a long page | Raise the screen timeout on your device. On an iPad it's Settings > Display & Brightness > Auto-Lock. |

## Files and folders

| Folder | What's in it |
|---|---|
| `Library` | Your books. Not in this repo; back it up yourself. |
| `data` | Your reading places, made when you start reading. Not in this repo; back this up too. |
| `cache` | Page pictures made from your books, up to about 8 GB. Not in this repo. You can delete it whenever the app is closed. |
| `app` | The app, ready to run, with the parts of .NET it needs. |
| `server` | The source code: C# on ASP.NET Core, and plain JavaScript in `server/wwwroot`. |

After changing the code, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), close the app and run `server\build.cmd`. It rebuilds `app` and needs the internet the first time.

## License

Manga Reader is under the [MIT License](LICENSE). It is built with .NET, PDFium, SkiaSharp and Html Agility Pack, which have [their own licenses](licenses/README.md).
