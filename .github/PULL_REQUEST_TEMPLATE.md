# Pull Request

## Describe your changes

Summarize the change and name the issue it fixes.

## Issue ticket number and link

Fixes #xxx

## Type of change

- [ ] Bug fix (non-breaking change that fixes an issue)
- [ ] New feature (non-breaking change that adds functionality)
- [ ] Breaking change (fix or feature that would cause existing functionality to stop working as expected)
- [ ] Documentation update
- [ ] Security hardening / Infrastructure update

## Verification & Release Checklist

### 1. Code Quality & Standards

- [ ] I have performed a self-review of my code.
- [ ] I have verified that the code compiles with zero warnings (`dotnet build -c Release -warnaserror`).
- [ ] I have verified that NuGet dependency audits pass without High/Critical alerts.
- [ ] I have successfully run `dotnet test` locally and all tests pass.

### 2. Thread Safety & Concurrency

- [ ] I have verified that all UI modifications from background tasks/timers run on `Dispatcher.UIThread`.
- [ ] I have ensured thread-safe access to cached models using atomic locking patterns.
- [ ] I have used cancellation-safe async code and avoided cancellation leaks in `finally` blocks.

### 3. Memory & Resource Management

- [ ] I have checked for and eliminated potential memory leaks from event handler subscriptions.
- [ ] I have used weak references (`WeakReference<T>`) for transient/modal control tracking.
- [ ] I have verified that all rented arrays (e.g. `ArrayPool<T>`) are cleared and returned in `finally` blocks.

### 4. Null Safety & Input Checks

- [ ] I have guarded against `NullReferenceException` on collection bounds and API results.
- [ ] I have verified timeout-safe regex evaluations.
- [ ] I have verified that file picker paths are checked for traversal and access safety.

### 5. Native AOT Compliance

- [ ] I have avoided reflection and dynamic JSON deserialization that break AOT compatibility (see Code style in `CONTRIBUTING.md` for the one exception).

### 6. Security Sandboxing

- [ ] **Security:** If modifying the Dockerfile, I have ensured least-privilege execution (`USER oneware`).
- [ ] **Security:** I have verified no sensitive credentials or daemon sockets are leaked in telemetry or volume mounts.
