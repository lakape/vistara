#import <PhotosUI/PhotosUI.h>
#import <UIKit/UIKit.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>

/// What the part made with Unity needs from iOS. It copies files that the user chooses to a folder of Vistara, where Inbox.cs finds them,
/// like Door.java on Android.

static const unsigned long long MOST_BYTES = 256ull << 20;
static const CGFloat LARGEST = 2048;

static NSURL *Home() {
    // Not in Documents: the Files app shows what is there, and the key of this iPhone lies in here.
    NSURL *support = [NSFileManager.defaultManager URLForDirectory:NSApplicationSupportDirectory inDomain:NSUserDomainMask appropriateForURL:nil create:YES error:nil];
    NSURL *home = [support URLByAppendingPathComponent:@"home" isDirectory:YES];
    [NSFileManager.defaultManager createDirectoryAtURL:home withIntermediateDirectories:YES attributes:nil error:nil];
    [home setResourceValue:@YES forKey:NSURLIsExcludedFromBackupKey error:nil];
    return home;
}

static UIViewController *Front() {
    for (UIScene *scene in UIApplication.sharedApplication.connectedScenes) {
        if (![scene isKindOfClass:UIWindowScene.class])
            continue;
        for (UIWindow *window in ((UIWindowScene *)scene).windows)
            if (window.isKeyWindow) {
                UIViewController *front = window.rootViewController;
                while (front.presentedViewController)
                    front = front.presentedViewController;
                return front;
            }
    }
    return nil;
}

/// What another app calls it, without anything that could lead out of the folder.
static NSString *Name(NSString *name) {
    NSMutableCharacterSet *plain = [NSMutableCharacterSet alphanumericCharacterSet];
    [plain addCharactersInString:@" _-"];
    NSString *clean = [[(name.stringByDeletingPathExtension ?: @"") componentsSeparatedByCharactersInSet:plain.invertedSet] componentsJoinedByString:@" "];
    clean = [clean stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceCharacterSet];
    return clean.length == 0 ? @"1" : [clean substringToIndex:MIN(60, clean.length)];
}

/// Upright, not too large, and without the place where it was taken. Null if it cannot be read.
static UIImage *Small(NSData *data, BOOL *isClear) {
    UIImage *picture = [UIImage imageWithData:data];
    if (!picture || picture.size.width < 1 || picture.size.height < 1)
        return nil;
    CGImageAlphaInfo alpha = CGImageGetAlphaInfo(picture.CGImage);
    *isClear = !(alpha == kCGImageAlphaNone || alpha == kCGImageAlphaNoneSkipFirst || alpha == kCGImageAlphaNoneSkipLast);
    CGFloat by = MIN(1, LARGEST / MAX(picture.size.width, picture.size.height));
    CGSize size = CGSizeMake(MAX(1, round(picture.size.width * by)), MAX(1, round(picture.size.height * by)));
    UIGraphicsImageRendererFormat *format = [UIGraphicsImageRendererFormat preferredFormat];
    format.scale = 1;
    format.opaque = !*isClear;
    format.preferredRange = UIGraphicsImageRendererFormatRangeStandard;
    return [[[UIGraphicsImageRenderer alloc] initWithSize:size format:format] imageWithActions:^(UIGraphicsImageRendererContext *) {
        [picture drawInRect:CGRectMake(0, 0, size.width, size.height)];
    }];
}

/// Puts what `fill` writes into the inbox. If that fails, an unknown file says so.
static void Put(NSString *purpose, BOOL (^fill)(NSURL *part)) {
    NSFileManager *files = NSFileManager.defaultManager;
    NSURL *inbox = [Home() URLByAppendingPathComponent:@"inbox" isDirectory:YES];
    NSString *lot = [NSString stringWithFormat:@"%lld-%@", (long long)(NSDate.date.timeIntervalSince1970 * 1000), purpose];
    NSURL *part = [inbox URLByAppendingPathComponent:[lot stringByAppendingString:@".part"] isDirectory:YES];
    [files createDirectoryAtURL:part withIntermediateDirectories:YES attributes:nil error:nil];
    if (!fill(part))
        [files createFileAtPath:[part URLByAppendingPathComponent:@"1.unknown"].path contents:nil attributes:nil];
    [files moveItemAtURL:part toURL:[inbox URLByAppendingPathComponent:lot isDirectory:YES] error:nil];
}

static void Arrive(NSURL *file, NSString *name, NSString *purpose) {
    Put(purpose, ^BOOL(NSURL *part) {
        NSNumber *bytes = nil;
        [file getResourceValue:&bytes forKey:NSURLFileSizeKey error:nil];
        if (!bytes || bytes.unsignedLongLongValue > MOST_BYTES)
            return NO;
        NSData *data = [NSData dataWithContentsOfURL:file options:NSDataReadingMappedIfSafe error:nil];
        if (data.length > 4 && memcmp(data.bytes, "glTF", 4) == 0)
            return [data writeToURL:[part URLByAppendingPathComponent:[Name(name) stringByAppendingString:@".glb"]] atomically:NO];
        BOOL isClear = NO;
        UIImage *picture = data ? Small(data, &isClear) : nil;
        if (!picture)
            return NO;
        NSData *small = isClear ? UIImagePNGRepresentation(picture) : UIImageJPEGRepresentation(picture, 0.92);
        return [small writeToURL:[part URLByAppendingPathComponent:[Name(name) stringByAppendingString:isClear ? @".png" : @".jpg"]] atomically:NO];
    });
}

@interface VistaraDoor : NSObject <UIDocumentPickerDelegate, PHPickerViewControllerDelegate>
@property(nonatomic, copy) NSString *purpose;
@property(nonatomic) CGFloat covered;
@property(nonatomic) CFTimeInterval asked;
@property(nonatomic) NSTimer *watch;
@end

@implementation VistaraDoor

+ (VistaraDoor *)only {
    static VistaraDoor *door;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        door = [VistaraDoor new];
        [NSNotificationCenter.defaultCenter addObserver:door selector:@selector(keyboard:) name:UIKeyboardWillChangeFrameNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:door selector:@selector(noKeyboard:) name:UIKeyboardWillHideNotification object:nil];
    });
    return door;
}

- (void)keyboard:(NSNotification *)about {
    CGRect frame = [about.userInfo[UIKeyboardFrameEndUserInfoKey] CGRectValue];
    UIView *view = Front().view;
    self.covered = view ? MAX(0, CGRectGetMaxY(view.bounds) - [view convertRect:frame fromView:nil].origin.y) * view.window.screen.nativeScale : 0;
}

- (void)noKeyboard:(NSNotification *)about {
    self.covered = 0;
}

/// Unity asks how much is covered in every picture, as long as somebody writes. If the field goes away while it is written in, Unity
/// forgets the keyboard, and nobody could close it.
- (void)writes {
    self.asked = CACurrentMediaTime();
    if (self.watch)
        return;
    __weak UIWindow *window = Front().view.window;
    self.watch = [NSTimer scheduledTimerWithTimeInterval:0.3 repeats:YES block:^(NSTimer *timer) {
        if (CACurrentMediaTime() - self.asked < 0.6)
            return;
        [timer invalidate];
        self.watch = nil;
        UIViewController *front = Front();
        // A dialog in front has a keyboard of its own.
        if (self.covered > 0 && front.view.window == window && !front.presentingViewController)
            [window endEditing:YES];
    }];
}

- (void)chooseFile {
    NSArray *types = [self.purpose isEqual:@"piece"] ? @[ [UTType typeWithFilenameExtension:@"glb"] ?: UTTypeData, UTTypeImage ] : @[ UTTypeImage ];
    UIDocumentPickerViewController *picker = [[UIDocumentPickerViewController alloc] initForOpeningContentTypes:types asCopy:YES];
    picker.delegate = self;
    [Front() presentViewController:picker animated:YES completion:nil];
}

- (void)choosePhoto {
    PHPickerConfiguration *wanted = [PHPickerConfiguration new];
    wanted.filter = PHPickerFilter.imagesFilter;
    PHPickerViewController *picker = [[PHPickerViewController alloc] initWithConfiguration:wanted];
    picker.delegate = self;
    [Front() presentViewController:picker animated:YES completion:nil];
}

/// iOS asks the user whether Vistara may see it. PhoneApp.cs looks for the link in it, and says so if there is none.
- (void)pasteLink {
    UIPasteboard *copied = UIPasteboard.generalPasteboard;
    NSString *text = (copied.hasURLs ? copied.URL.absoluteString : copied.string) ?: @"";
    NSData *link = [[text substringToIndex:MIN(8192, text.length)] dataUsingEncoding:NSUTF8StringEncoding allowLossyConversion:YES];
    Put(self.purpose, ^BOOL(NSURL *part) { return [link writeToURL:[part URLByAppendingPathComponent:@"1.link"] atomically:NO]; });
}

- (void)documentPicker:(UIDocumentPickerViewController *)picker didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls {
    NSString *purpose = self.purpose;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        for (NSURL *url in urls) {
            Arrive(url, url.lastPathComponent, purpose);
            // It is a copy that iOS has made for this app.
            [NSFileManager.defaultManager removeItemAtURL:url error:nil];
        }
    });
}

- (void)picker:(PHPickerViewController *)picker didFinishPicking:(NSArray<PHPickerResult *> *)results {
    [picker dismissViewControllerAnimated:YES completion:nil];
    NSString *purpose = self.purpose;
    for (PHPickerResult *result in results)
        [result.itemProvider loadFileRepresentationForTypeIdentifier:UTTypeImage.identifier completionHandler:^(NSURL *url, NSError *) {
            Arrive(url, result.itemProvider.suggestedName, purpose);
        }];
}

@end

static NSString *Text(const char *text) { return text ? @(text) : @""; }

extern "C" {

/// Freed by the caller.
char *VistaraHome() { return strdup(Home().path.UTF8String); }

/// The texts are of the menu that asks where the picture is. Without one for a link, there is no such way.
void VistaraChoose(const char *purpose, const char *photos, const char *files, const char *link, const char *cancel) {
    VistaraDoor *door = VistaraDoor.only;
    door.purpose = Text(purpose);
    UIAlertController *menu = [UIAlertController alertControllerWithTitle:nil message:nil preferredStyle:UIAlertControllerStyleActionSheet];
    [menu addAction:[UIAlertAction actionWithTitle:Text(photos) style:UIAlertActionStyleDefault handler:^(UIAlertAction *) { [door choosePhoto]; }]];
    [menu addAction:[UIAlertAction actionWithTitle:Text(files) style:UIAlertActionStyleDefault handler:^(UIAlertAction *) { [door chooseFile]; }]];
    if (link)
        [menu addAction:[UIAlertAction actionWithTitle:Text(link) style:UIAlertActionStyleDefault handler:^(UIAlertAction *) { [door pasteLink]; }]];
    [menu addAction:[UIAlertAction actionWithTitle:Text(cancel) style:UIAlertActionStyleCancel handler:nil]];
    [Front() presentViewController:menu animated:YES completion:nil];
}

bool VistaraShare(const char *path) {
    NSString *file = Text(path);
    UIViewController *front = Front();
    if (!front || ![NSFileManager.defaultManager fileExistsAtPath:file])
        return false;
    UIActivityViewController *sheet = [[UIActivityViewController alloc] initWithActivityItems:@[ [NSURL fileURLWithPath:file] ] applicationActivities:nil];
    [front presentViewController:sheet animated:YES completion:nil];
    return true;
}

/// In pixels of the screen.
int VistaraUnderKeyboard() {
    [VistaraDoor.only writes];
    return (int)VistaraDoor.only.covered;
}

/// The picture of a model as a PNG, which Unity can read. Null if it cannot be read. VistaraFree frees it.
unsigned char *VistaraFromWebP(const unsigned char *picture, int length, int *size) {
    @autoreleasepool {
        BOOL isClear = NO;
        UIImage *read = Small([NSData dataWithBytesNoCopy:(void *)picture length:length freeWhenDone:NO], &isClear);
        NSData *png = read ? UIImagePNGRepresentation(read) : nil;
        if (!png)
            return nullptr;
        unsigned char *bytes = (unsigned char *)malloc(png.length);
        memcpy(bytes, png.bytes, png.length);
        *size = (int)png.length;
        return bytes;
    }
}

void VistaraFree(void *bytes) { free(bytes); }

/// The scan app hears this and shows itself again.
void VistaraLeave() {
    dispatch_async(dispatch_get_main_queue(), ^{ [NSNotificationCenter.defaultCenter postNotificationName:@"VistaraLeave" object:nil]; });
}

}
