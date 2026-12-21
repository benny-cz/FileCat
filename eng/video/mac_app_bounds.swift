import Foundation
import CoreGraphics
let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? NSArray ?? []
for case let window as NSDictionary in windows {
    guard (window[String(describing: kCGWindowOwnerName)] as? String) == "FileCat",
          let number = window[String(describing: kCGWindowNumber)] as? Int,
          let bounds = window[String(describing: kCGWindowBounds)] as? NSDictionary,
          let x = bounds["X"] as? Int,
          let y = bounds["Y"] as? Int,
          let width = bounds["Width"] as? Int,
          let height = bounds["Height"] as? Int else { continue }
    print("\(number) \(x) \(y) \(width) \(height)")
}
