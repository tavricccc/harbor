package main

import (
	"bytes"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"testing"
	"time"

	"github.com/GopeedLab/gopeed/pkg/base"
	"github.com/GopeedLab/gopeed/pkg/download"
	"github.com/GopeedLab/gopeed/pkg/rest"
	"github.com/GopeedLab/gopeed/pkg/rest/model"
)

// Abandoned probes must release their prefetch file on expiry and shutdown,
// while a task being created from a probe keeps it.
func TestResolveCacheReleasesPrefetch(t *testing.T) {
	payload := bytes.Repeat([]byte("Harbor resolve cache\n"), 200000)
	fixture := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		http.ServeContent(pacedWriter{w}, r, "fixture.bin", time.Unix(0, 0), bytes.NewReader(payload))
	}))
	defer fixture.Close()
	root := t.TempDir()
	temp := filepath.Join(root, "temp")
	if _, err := rest.Start(&model.StartConfig{Address: "127.0.0.1:0", Storage: model.StorageBolt, StorageDir: root, TempDir: temp, ApiToken: "test", ProductionMode: false}); err != nil {
		t.Fatal(err)
	}
	defer rest.Stop()
	cache := trackResolves(func(id string) {
		if err := rest.Downloader.ReleaseResolve(id); err != nil {
			t.Error(err)
		}
	})
	prefetchFiles := func() int {
		matches, _ := filepath.Glob(filepath.Join(temp, "gopeed-prefetch-*"))
		return len(matches)
	}
	resolve := func() string {
		resolved, err := rest.Downloader.Resolve(&base.Request{URL: fixture.URL + "/fixture.bin"})
		if err != nil {
			t.Fatal(err)
		}
		return resolved.ID
	}
	waitFiles := func(want int) {
		deadline := time.Now().Add(10 * time.Second)
		for prefetchFiles() != want && time.Now().Before(deadline) {
			time.Sleep(20 * time.Millisecond)
		}
		if got := prefetchFiles(); got != want {
			t.Fatalf("prefetch files = %d, want %d", got, want)
		}
	}

	expired := resolve()
	waitFiles(1)
	now := time.Now()
	cache.track(expired, now)
	if released := cache.expire(now.Add(resolveTTL-time.Second), resolveTTL); released != 0 {
		t.Fatalf("fresh resolve released: %d", released)
	}
	if released := cache.expire(now.Add(resolveTTL), resolveTTL); released != 1 {
		t.Fatalf("expired resolves released = %d, want 1", released)
	}
	waitFiles(0)
	if _, err := rest.Downloader.Create(expired); err == nil {
		t.Fatal("expired resolve still creates a task")
	}

	// A probe a task already took stays with the task when it expires.
	taken := resolve()
	waitFiles(1)
	cache.track(taken, now)
	id, err := rest.Downloader.CreateWithOptions(taken, &base.Options{Path: filepath.Join(root, "downloads")})
	if err != nil {
		t.Fatal(err)
	}
	if released := cache.expire(now.Add(resolveTTL), resolveTTL); released != 1 {
		t.Fatalf("taken resolve not swept: %d", released)
	}
	if task := rest.Downloader.GetTask(id); task == nil {
		t.Fatal("releasing a taken resolve removed its task")
	}
	if err := rest.Downloader.Delete(&download.TaskFilter{IDs: []string{id}}, true); err != nil {
		t.Fatal(err)
	}
	waitFiles(0)
	cache.close()
}

// The resolve endpoint's answer names the probe to expire; failures name none.
func TestResolveCacheRecordsHandedOutProbes(t *testing.T) {
	cache := trackResolves(func(string) {})
	answers := map[string]string{
		"ok":     `{"code":0,"data":{"id":"probe-1","res":{"name":"a"}}}`,
		"failed": `{"code":1000,"msg":"unreachable"}`,
		"direct": `{"code":0,"data":{"res":{"name":"b"}}}`,
	}
	next := http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { w.Write([]byte(answers[r.URL.RawQuery])) })
	handler := cache.handler(next)
	for query, answer := range answers {
		recorder := httptest.NewRecorder()
		handler.ServeHTTP(recorder, httptest.NewRequest(http.MethodPost, "/api/v1/resolve?"+query, nil))
		if recorder.Body.String() != answer {
			t.Fatalf("response changed for %s", query)
		}
	}
	if len(cache.seen) != 1 || cache.seen["probe-1"].IsZero() {
		t.Fatalf("tracked probes = %v, want only probe-1", cache.seen)
	}
}
