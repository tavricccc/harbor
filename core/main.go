package main

import (
	"flag"
	"os"
)

type coreOptions struct {
	root, ui, icon, language string
	apiPort                  int
	shutdown                 bool
}

// Windows cannot remove or rename a file that mmap storage keeps mapped, so
// torrents use classic file IO. The library reads this when it creates storage.
func init() {
	if err := os.Setenv("TORRENT_STORAGE_DEFAULT_FILE_IO", "classic"); err != nil {
		panic(err)
	}
}

func main() {
	var options coreOptions
	flag.StringVar(&options.root, "data", "", "Application data directory")
	flag.StringVar(&options.ui, "ui", "", "Native frontend executable")
	flag.StringVar(&options.icon, "icon", "", "Tray icon path")
	flag.IntVar(&options.apiPort, "port", 18762, "Local API port")
	flag.StringVar(&options.language, "language", "en-US", "Interface language")
	flag.BoolVar(&options.shutdown, "shutdown", false, "Gracefully stop the running core")
	flag.Parse()
	if options.root == "" {
		panic("--data is required")
	}
	if options.shutdown {
		if err := shutdownCore(options.root); err != nil {
			panic(err)
		}
		return
	}
	if err := runCore(options); err != nil {
		panic(err)
	}
}
