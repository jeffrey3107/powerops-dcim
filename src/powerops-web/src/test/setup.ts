import '@testing-library/jest-dom/vitest'

// jsdom has no layout, so Recharts needs a stand-in observer.
globalThis.ResizeObserver = class { observe() {} unobserve() {} disconnect() {} }
