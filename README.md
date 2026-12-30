# Quick Deck

An animated quick-launch deck for Windows 10 and 11. Your websites, folders and apps sit behind a small arrow at the edge of the screen, and open as a multiverse of spinning Earths. It's a single C# file with nothing to install.

![Eight Earths fan out from the edge of the screen, are struck by green lightning, collide and fly back into place](docs/multiverse.gif)

## Download

1. Get `QuickDeck.exe` from the latest release on the **Releases** page.
2. Move it to a folder you'll keep, then run it.

The program isn't signed, so Windows SmartScreen may warn you the first time. You can read the source here and build it yourself instead.

## Use

Buttons that open websites, folders, apps and files. Websites open in Chrome if it's installed, otherwise in your default browser.

- **Add a button:** click **+**.
- **Edit, move or remove one:** right-click it.
- **Change the shape:** right-click and choose **Layout** for horizontal, vertical, or an arrow at the left or right edge of the screen.

### The multiverse

With the arrow layout, point at the arrow and your buttons fan out as a semicircle of spinning Earths.

- There are eight kinds: blue, jungle, desert, crystal, fire, toxic, ice and machine.
- Green lightning strikes them, and they crack, glow and heal.
- They slowly drift together, collide and fly back into place.
- Pointing at an Earth raises its shield and holds everything still, so it's easy to click.

Under **Layout** you can set when they start moving and how long they take to collide, show a starry sky behind them, or turn the theme off for a plain semicircle.

![The same semicircle with the starry sky turned on](docs/starry-sky.png)

You can also add a picture beside the arrow. Save it as `villain.png` or `villain.jpg` next to `QuickDeck.exe`; plain backgrounds are removed for you. Only share pictures you have the rights to.

## Build

Run `build.cmd`. It uses the C# compiler included in Windows and puts `QuickDeck.exe` in `dist`.

## Privacy and removal

Quick Deck doesn't connect to the internet itself or collect anything. Settings are kept in `%AppData%\QuickDeck`.

To remove it, untick **Start with Windows**, choose **Exit**, and delete the program and that folder.

## License

[MIT](LICENSE)
