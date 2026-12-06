package main

import (
	"bytes"
	"encoding/json"
	"net/http"
	"sync"
	"time"
)

const resolveTTL = 10 * time.Minute

// Gopeed keeps a resolved fetcher until a task consumes it or a client
// releases it, and the fetcher keeps prefetching into gopeed-prefetch-*.
// Harbor's forms release their probes, but a closed confirmation or a crashed
// window cannot, so expire every probe the API hands out. Releasing a probe a
// task already took is a no-op, and the engine releases the rest on shutdown.
type resolveCache struct {
	release func(id string)
	mutex   sync.Mutex
	seen    map[string]time.Time
	stop    chan struct{}
	done    chan struct{}
}

func trackResolves(release func(id string)) *resolveCache {
	return &resolveCache{release: release, seen: map[string]time.Time{}}
}

func (c *resolveCache) start(interval time.Duration) {
	c.stop, c.done = make(chan struct{}), make(chan struct{})
	go func() {
		defer close(c.done)
		ticker := time.NewTicker(interval)
		defer ticker.Stop()
		for {
			select {
			case now := <-ticker.C:
				c.expire(now, resolveTTL)
			case <-c.stop:
				return
			}
		}
	}()
}

func (c *resolveCache) track(id string, now time.Time) {
	c.mutex.Lock()
	c.seen[id] = now
	c.mutex.Unlock()
}

// expire releases probes handed out at least ttl ago.
func (c *resolveCache) expire(now time.Time, ttl time.Duration) int {
	c.mutex.Lock()
	var expired []string
	for id, handed := range c.seen {
		if now.Sub(handed) >= ttl {
			expired = append(expired, id)
			delete(c.seen, id)
		}
	}
	c.mutex.Unlock()
	for _, id := range expired {
		c.release(id)
	}
	return len(expired)
}

func (c *resolveCache) close() {
	if c.stop != nil {
		close(c.stop)
		<-c.done
	}
}

// Record the id of every probe the resolve endpoint returns.
func (c *resolveCache) handler(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost || r.URL.Path != "/api/v1/resolve" {
			next.ServeHTTP(w, r)
			return
		}
		recorder := &responseRecorder{ResponseWriter: w}
		next.ServeHTTP(recorder, r)
		var result struct {
			Code int `json:"code"`
			Data struct {
				ID string `json:"id"`
			} `json:"data"`
		}
		if json.Unmarshal(recorder.body.Bytes(), &result) == nil && result.Code == 0 && result.Data.ID != "" {
			c.track(result.Data.ID, time.Now())
		}
	})
}

type responseRecorder struct {
	http.ResponseWriter
	body bytes.Buffer
}

func (r *responseRecorder) Write(data []byte) (int, error) {
	r.body.Write(data)
	return r.ResponseWriter.Write(data)
}
