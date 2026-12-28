# Good tests

These tests caught a mistake or a regression between 2026-11-27 and 2026-12-27: each went red for a fault in the product's code, in a commit or in an
agent's run on the owner's computer. Do not delete one or weaken it without a better test for the same fault. The list comes from the test purge of
2026-12-28. A test that is not here may still be good: it may be the only cover for trust, data loss, redaction, undo or cancellation.

- `CompletionTests`: `SuggestionsStillComeAfterAProblemsCardOfferedItsFixes`
- `ConsoleLinksTests`: `Osc8LinksCoverHttpHttpsAndFileOnly`
- `EditorSplitTests`: `ATabsMenuSplitsAndJoinsItsOwnGroupAndTheWindowMenuListsTheSplits`, `ClosingASplitsLastTabCollapsesItAndTheFileGoesWithItsLastTab`, `OneFileInTwoSplitsIsOneTextAndAnEditInOneShowsInTheOther`, `UnsplitJoinsOneSplitAndUnsplitAllJoinsThemAll`
- `FileOwnerParityTests`: `AFixturesFilesAreOfWhatTheyWere`
- `FileReadsTests`: `ARefreshIsOfTheFilesTheBuildHasAndOfOneModel`, `AWindowClosedBeforeTheAnswersAreMadeHearsNothingOfThem`, `AnAgentIsToldWhatTheWindowShows`, `AnEditOfSeveralFilesWaitsForAWholeModel`, `EveryFileIsOfOneModuleBeforeTheAnswersAreMadeAndAfter`, `QuickDocNamesTheFilesModuleAndNeverTheFirst`, `TheExplorerMarksWhatEverySetHasAndWrites`, `TheTestsAtTheCaretAreOfTheFilesModuleAndSet`
- `FormCompilerTests`: `FormsInResourceRootsAndSidecarResourcesInSourceRootsAreBuiltAndCopied`
- `FormDesignerTests`: `ACaptionDragLetGoOffTheCanvasMovesNothing`, `ACaptionDragStopsWhenTheGridChangesUnderIt`, `ADeleteAgreedToAfterTheCaptionedGridChangedDeletesNothing`, `ARowSwingGivesNoHeightStillHasACaptionToChooseAndDeleteFrom`, `BesideAShortFieldSpanningTwoColumnsADropAddsTheColumnPastItsSpan`, `CaptionsOfAGridCutOffByAViewportStayInsideWhatShows`, `DeleteIsRefusedWhereTheGridWouldBeLeftWithoutARow`, `InAGridWhoseFirstRowsAreScrolledOutOfSightADragToTheTopGoesBeforeTheFirstRowShown`, `OnANarrowComponentEachHandlesMiddleTakesThatHandleNotACornerReachingOverIt`, `TheChosenGridsColumnCaptionsAreChosenByClicksAndTheirMenuInsertsAndSplitsAsOneUndoStepEach`
- `FormPreviewWireTests`: `TheStagedPreviewerSaysWhereTheXmlBreaksAndNotesAnUnbuiltComponent`
- `FormTextEditsTests`: `ACornerDraggedAlongOneAxisKeepsTheSpanOfTheOtherWhereThePaintedComponentDoesNotFillItsCells`, `ADropOnARowOrColumnLaidOutWithNoRoomFillsItsCellInsteadOfInsertingAnother`, `ASpanInsertBesideAComponentSpreadsItsNeighboursOverTheNewColumn`
- `FxmlControllerBridgeTests`: `AHandlerInAnEmptyClassAndAClassClosedOnOneLine`, `TheControllerIsReadPastCommentsStringsInitializersAndNestedClasses`
- `FxmlControllerSyncTests`: `ACustomControlUnderSeveralStarImportsIsBoundByTheProjectsClass`, `BindFxmlAddsTheFieldAndItsImportToTheClosedControllerWithoutTouchingItsMethods`
- `FxmlDesignerTests`: `DesignIsKeptForTheFolderAndARestrictedFolderStillStartsNoPreviewer`, `EditingTheInspectorUpdatesTheTextAsOneUndoStepEach`, `ThePaletteListsOneEntryARowAndFoldsAGroupAway`
- `FxmlTextEditsTests`: `AChildIsInsertedOnItsOwnLineWithItsImportAndOneUndoPutsTheTextBack`, `PaddingIsWrittenAsItsInsetsElement`, `TheTreeReadsObjectsThroughPropertyElements`
- `JavaModelTests`: `ALibrarysSourcesOpenBeforeAndAfterAReload`
- `JdtlsKotlinBundleTests`: `TheJavaServerCompilesAnIntelliJModuleBesideTheBuildsClassesNotOverThem`
- `KotlinClassBridgeTests`: `JavaResolvesAGradleProjectThatIsOnlyCompiledAgainst`
- `KotlinCutoverTests`: `ALinkInAFolderIntelliJBuildsIsSaidToBeLeftOutOfKotlinAlone`, `TheKotlinServerIsGivenEachChangeOfALinkOnce`, `WhatWritesChangesNothingWithoutAnAnswer`
- `KotlinImportTests`: `ABuildWithoutKotlinLoadsNothingOfIt`
- `KotlinModelLifecycleTests`: `ClosingBetweenEndsAllTheSame`, `OneThatComesLateDoesNotTakeThePlaceOfANewerOne`
- `KotlinVariantImportTests`: `AnAndroidModuleIsReadInTheVariantTheServerWouldTake`, `OfflineAMultiplatformModuleSaysWhatItLacks`, `TheVariantAskedForIsReadAndNothingOfTheOneBefore`, `WithoutAnSdkAllElseOfAnAndroidModuleIsRead`
- `LaunchTargetTests`: `ASetThatIsGoneIsSaid`, `IntelliJModulesAreCompiledInTheOrderOfTheirKeys`, `ModulesOfOneNameAreRefusedAndNamed`, `TheMainSetsOutputsAndClasspathAreOfOneSet`
- `LinkedBuildTests`: `ABuildStopsWithTheTrustOfItsFolder`
- `LinkedBuildsPageTests`: `ADamagedFileOfRunsIsKeptThoughTheLinkIsAnotherWindows`, `CancelInTheStripIsOfItsOwnBuildAloneAndManageAsksForThePage`, `TheStripWrapsAndScrollsBeyondThreeLines`
- `LinkedBuildsStateTests`: `AnUnlinkIsOfTheLinkItWasAskedFor`, `TheBuildThatWasShownIsLinkedOrNone`, `TrustIsGivenAndKeptOnlyAsThingsStandThen`
- `LinkedJavaModelTests`: `ALongNameIsCutAndStillItsOwn`, `TwoFoldersMakeTwoNamesWhateverTheCase`
- `LinkedJavaServerTests`: `ALinkUnlinkedAndLinkedAgainIsGivenAnew`, `AServerThatDidNotTakeTheModelIsAskedAgain`, `AnotherModelOfTheSameProjectsIsNotWritten`, `ClassesThatWentAreForgotten`, `ModelsReplacedAsTheyWereMadeReadyAreNotGiven`, `OfTwoWritesTheLastIsGiven`, `OnlyAnotherModelIsGivenAgain`, `TheSameModelIsGivenAgainOnlyWhereTheDiskIsAnother`, `TrustTakenBackAndGivenAgainHasTheModelGivenAnew`, `WhatIsWrittenAsTheProjectsAreMadeIsAnotherDiskTheNextTime`
- `LinkedKotlinModelTests`: `TheOpenedFoldersOwnBuildDecidesTheRoute`
- `LinkedKotlinServerTests`: `AGeneratedFolderIsGivenOnceABuildMadeIt`, `WhatIsWrittenAsTheWorkspaceIsMadeIsAnotherDiskTheNextTime`
- `LinkedListTests`: `WhatABuildToolSaysLosesItsSecretsAlone`
- `LinkedWindowTests`: `ABuildThatFailsIsNamedAndTheOthersAreRead`, `ADamagedFileOfGradleRunsIsSetAsideOnceAsked`, `AFixIsOfTheModelOfItsFilesBuild`, `AFormIsOfItsOwnBuild`, `AFormsPackageIsWhatItsBuildSays`, `AFrameThatAServerFindsIsOfTheBuildThatWroteIt`, `AJdkIsForTheLinkItWasChosenFor`, `ANamedTaskOutlivesItsLinkAndABuildDoesNot`, `AReloadCancelledDuringTheRefreshIsNotToldAsRead`, `EachCauseIsSaidInWordsOfItsOwn`, `EachCoreIsDebuggedAndProfiledFromItsFile`, `OpenFileSaysWhyADamagedFileCannotBeShown`, `ProblemsOfAFileItsBuildLeavesOutGo`, `ProfilesThatAreOffAreKnownOfEachBuild`, `RefreshReadsTheBuildsWhoseFilesChangedAndNoOther`, `RetryJavaImportGoesOnWhereANewerImportFoundTheSameModel`, `RunSaysWhyItsBuildCannotBeRun`, `RunTargetsAreThoseOfAWindowOpenedAnew`, `TheMenusHaveTheCommandsOfLinksOnlyWhileThereIsOne`, `TheOpenedBuildsReloadCancelledDuringTheRefreshIsSaidAndLinksAreRead`, `TheRunMenuTellsRunsOfOneNameApartAndCurrentFileFollowsTheFile`
- `LinkedWorkTests`: `AskingForTasksEndsWithItsBuild`, `WhatTheBuildToolRunsEndsOrGoesOnByWhatItIs`
- `LinkedWorkspaceTests`: `AChangeOfHealthAloneIsTheSameHold`, `AHoldEndsWithTheTrustOfAnyOwnerAndTheFolder`, `AHoldIsReplacedByAnyOwnersNextModelAndTheOthersAreTheSame`, `AnOwnerThatGoesLeavesTheOthersTheNextHold`
- `NoPassengerInUiTests`: `NoLiteralWayfarerBuildsSaysPassenger`
- `PreviewsAndExplorerTests`: `AddExistingItemCopiesOrLinksFilesInAsOneUndoStep`
- `ProjectTrustTests`: `OnlyAModelThatIsTheSessionsIsAChange`
- `RepeatedWorkTests`: `WhatAChangeCosts`
- `ServerAddressTests`: `AWindowsPathIsReadWithItsDriveEscapedOrNot`, `EveryAnswerThatNamesFilesTakesAnEscapedDrive`
- `SyntaxColourTests`: `EveryLanguageIsOneAThemeCanName`
- `WorkspaceChangeTests`: `AStepLeavesWhatAWindowOpenedAnewHas`
- `WorkspaceChangesTests`: `ACycleEndsAndWhatIsOfTheOwnerConcernsAll`, `AnOrderIsFoundWhereItCounts`, `EveryFieldOfTheModelIsDecided`, `KotlinSetsAreReachedByWhatTheyRefineAndSee`, `NoValueOfAnOptionIsSaid`, `OnlyWhatIsAskedOfDependentsMakesAnIndex`, `WhatUsesAChangedSetIsWhatTheChangeReaches`, `WithNothingToCompareEverythingChanged`
- `WorkspaceImportTests`: `AFailedImportKeepsTheLastGoodSnapshotStaleAndARepairRestoresIt`, `AnOpenThatWaitsForTheShellGivesWayToTheFolderOpenedSince`, `BuildSrcAndEachIncludedBuildAreImportedOnce`, `EachMavenSetHasItsOwnContextWhateverIsBuiltTurnedOffOrBroken`, `TheJdksReachAGradleThatFailsOnWarningsAndOneItStarts`
- `WorkspacePublicationTests`: `AFolderClosedDuringItsImportTakesNothingOfItAndTellsNothingMore`, `AModelThatFailedInPartIsReopenedAsItWasAcceptedAndImportedAgain`, `AModuleKeptFromTheModelBeforeIsWrittenWhateverTheCacheHas`, `ASecretArgumentIsNotKept`, `ASuccessThatComesAfterItsCancellationChangesNothing`, `ASwitchDuringAnImportTakesNothingOfTheOldFolder`, `ATemporaryFileLongLeftIsTakenAway`, `AWordPassedOnWhoseImportGaveNoModelLeavesItStale`, `AnImportsEndIsNeverToldBeforeItsBeginning`, `AnOlderModelIsNotKeptWhereTheNewerCouldNotBe`, `AnOlderSuccessThatComesAfterTheNewerChangesNothing`, `AnOpenThatLostItsPlaceAsItReadTakesNoOthers`, `EveryImportStillRunningIsToldOfAsTheFolderCloses`, `NothingIsKeptOnceTrustIsTakenBackOrTheFolderClosedAsItIsWritten`, `ThePomThatDoesNotReadTakesNoModuleOfItsOwnWithIt`, `TrustTakenBackDuringAnEvaluationLeavesNothingOfIt`, `TwoWritesThatEndBackwardsLeaveTheNewer`, `WhatIsNoModelOfTheFolderIsNoCache`, `WhatWasLastGoodOutlivesAnyNumberOfFailures`
